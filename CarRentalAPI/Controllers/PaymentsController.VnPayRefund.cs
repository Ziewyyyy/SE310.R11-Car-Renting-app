using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public partial class PaymentsController
{
    public record GatewayRefundDto(Guid RequestId, decimal Amount, string Reason);
    public record ReconcileRefundDto(bool Confirmed, string Evidence);

    [Authorize(Roles = UserRoles.Admin)]
    [HttpPost("{id:guid}/vnpay-refund")]
    public async Task<IActionResult> RefundViaVnPay(Guid id, GatewayRefundDto input, [FromServices] VnPayRefundGateway gateway)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var reason = input.Reason.Trim();
        if (input.RequestId == Guid.Empty || input.Amount <= 0 ||
            decimal.Truncate(input.Amount) != input.Amount || reason.Length is < 3 or > 500)
            return BadRequest(new { message = "Nhập số tiền nguyên dương và lý do hoàn tiền." });
        if (!gateway.IsConfigured) return StatusCode(503, new { message = "Chưa cấu hình dịch vụ hoàn tiền VNPay." });

        Payment payment;
        Booking booking;
        Refund refund;
        await using (var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            try
            {
                var original = await _db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id);
                if (original is null) return NotFound();
                payment = original;
                var rental = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == payment.BookingId);
                if (rental is null) return NotFound();
                booking = rental;
                var duplicate = payment.Status == "Verified" &&
                    (booking.Status == "Cancelled" || await PaidAsync(booking.Id) + payment.Amount > booking.AmountDue);
                if (payment.Method != "VNPay" ||
                    string.IsNullOrWhiteSpace(payment.TransactionCode) || string.IsNullOrWhiteSpace(payment.VnPayCreatedDate) ||
                    !(duplicate || payment.Status == "Success" && booking.Status is ("Completed" or "Cancelled")))
                    return Conflict(new { message = "Giao dịch không đủ điều kiện hoàn qua VNPay." });
                if (duplicate && input.Amount != payment.Amount)
                    return BadRequest(new { message = "Giao dịch dư phải hoàn toàn bộ để tránh ghi nhận tiền hai lần." });

                var reference = input.RequestId.ToString("N").ToUpperInvariant();
                var existing = await _db.Refunds.AsNoTracking().SingleOrDefaultAsync(r => r.Reference == reference);
                if (existing is not null)
                {
                    if (existing.PaymentId != id || existing.Amount != input.Amount)
                        return Conflict(new { message = "Mã yêu cầu đã được dùng cho giao dịch khác." });
                    return Ok(new { existing.Id, existing.Status });
                }
                if (await _db.Refunds.AnyAsync(r => r.PaymentId == id && (r.Status == "PendingGateway" || r.Status == "QueuedGateway")))
                    return Conflict(new { message = "Cần đối soát yêu cầu VNPay đang chờ trước." });
                var refunded = await _db.Refunds.Where(r => r.PaymentId == id && r.Status == "Success")
                    .SumAsync(r => (decimal?)r.Amount) ?? 0m;
                if (input.Amount > payment.Amount - refunded || (!duplicate && input.Amount > await VnPayAutoRefund.RemainingSettlementAsync(_db, booking))) return Conflict(new { message = "Số tiền hoàn vượt phần còn lại." });

                refund = new Refund
                {
                    PaymentId = id, Amount = input.Amount, Reference = reference, Reason = reason, Status = "PendingGateway"
                };
                _db.Refunds.Add(refund);
                AddRefundAudit(actor, refund.Id, "RequestVnPayRefund");
                await _db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex) ||
                ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Conflict(new { message = "Yêu cầu đã được gửi hoặc giao dịch vừa thay đổi. Hãy tải lại để đối soát." });
            }
        }

        // Persist the request before calling the gateway. An ambiguous result must never trigger a retry.
        if (!await gateway.SendAsync(payment, refund, actor))
            return Accepted(new { refund.Id, refund.Status });

        var success = await ResolveGatewayRefundAsync(refund.Id, booking, actor, true, "Phản hồi VNPay đã xác minh");
        return Ok(new { refund.Id, Status = success ? "Success" : "PendingGateway" });
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("{id:guid}/vnpay-refund/{refundId:guid}/reconcile")]
    public async Task<IActionResult> ReconcileGatewayRefund(Guid id, Guid refundId, ReconcileRefundDto input)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var evidence = input.Evidence.Trim();
        if (evidence.Length is < 5 or > 500)
            return BadRequest(new { message = "Nhập mã chứng từ hoặc thông tin đối soát từ VNPay." });
        var booking = await (from payment in _db.Payments.AsNoTracking()
                             join rental in _db.Bookings.AsNoTracking() on payment.BookingId equals rental.Id
                             where payment.Id == id && _db.Refunds.Any(r => r.Id == refundId && r.PaymentId == id)
                             select rental).SingleOrDefaultAsync();
        if (booking is null) return NotFound();

        if (await _db.Refunds.AnyAsync(r => r.Id == refundId && r.CreatedAt > DateTime.UtcNow.AddMinutes(-1)))
            return Conflict(new { message = "Đợi ít nhất một phút từ lúc gửi yêu cầu rồi kiểm tra trạng thái trên VNPay." });

        var updated = await ResolveGatewayRefundAsync(refundId, booking, actor, input.Confirmed, evidence);
        return updated ? NoContent() : Conflict(new { message = "Yêu cầu đã được đối soát." });
    }

    private async Task<bool> ResolveGatewayRefundAsync(Guid refundId, Booking booking, Guid actor, bool paid, string evidence)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();
        var changed = await _db.Refunds.Where(r => r.Id == refundId && r.Status == "PendingGateway")
            .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.Status, paid ? "Success" : "Failed")
                .SetProperty(r => r.ResolutionEvidence, evidence));
        if (changed == 0) return false;
        AddRefundAudit(actor, refundId, paid ? "ConfirmVnPayRefund" : "RejectVnPayRefund");
        if (paid)
        {
            var paymentId = await _db.Refunds.Where(r => r.Id == refundId).Select(r => r.PaymentId).SingleAsync();
            // Verified refunds are accepted only for complete duplicate/cancelled payments.
            await _db.Payments.Where(p => p.Id == paymentId && p.Status == "Verified")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "Refunded"));
        }
        if (paid)
            _publisher.Add(booking.CustomerId, "payment", "Đã hoàn tiền qua VNPay", $"Khoản hoàn cho đơn {booking.Id} đã được xác nhận.");
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    private void AddRefundAudit(Guid actor, Guid refundId, string action) =>
        _db.AuditLogs.Add(new AuditLog { ActorId = actor, Action = action, EntityName = nameof(Refund), EntityId = refundId.ToString() });
}
