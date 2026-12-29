using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record PaymentCreateDto(Guid BookingId, string Method, bool PayFull, DateTimeOffset? PickupAppointmentAt = null);
public record RecordRefundDto(decimal Amount, string Reference, string Reason);

[ApiController]
[Route("payments")]
public class PaymentsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly NotificationPublisher _publisher;
    public PaymentsController(AppDbContext db, NotificationPublisher publisher) { _db = db; _publisher = publisher; }

    // GET /payments?status=  (Staff, Admin) - kiểm tra giao dịch
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var q = from p in _db.Payments.AsNoTracking()
                join b in BookingAccess.VisibleTo(_db.Bookings, User) on p.BookingId equals b.Id
                where status == null || p.Status == status
                orderby p.PaidAt descending
                select new
                {
                    p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, p.Status, p.TransactionCode,
                    CustomerName = b.Customer.FullName, BookingStatus = b.Status,
                    QueuedGatewayRefund = _db.Refunds.Any(r => r.PaymentId == p.Id && r.Status == "QueuedGateway"),
                    PendingGatewayRefundId = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => (Guid?)r.Id).FirstOrDefault(),
                    PendingGatewayRefundReference = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => r.Reference).FirstOrDefault(),
                    PendingGatewayRefundAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => (decimal?)r.Amount).FirstOrDefault(),
                    RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                        .Sum(r => (decimal?)r.Amount) ?? 0m
                };
        return Ok(await q.ToListAsync());
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var currentUserId = GetCurrentUserId();
        if (currentUserId is null) return Unauthorized();
        var q = from p in _db.Payments.AsNoTracking()
                join b in _db.Bookings on p.BookingId equals b.Id
                where b.CustomerId == currentUserId.Value
                orderby p.PaidAt descending
                select new
                {
                    p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, p.Status, p.TransactionCode,
                    CarName = b.Car.Name,
                    QueuedGatewayRefund = _db.Refunds.Any(r => r.PaymentId == p.Id && r.Status == "QueuedGateway"),
                    PendingGatewayRefundId = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway").Select(r => (Guid?)r.Id).FirstOrDefault(),
                    RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                        .Sum(r => (decimal?)r.Amount) ?? 0m
                };
        return Ok(await q.ToListAsync());
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPost("{id:guid}/refunds")]
    public async Task<IActionResult> RecordRefund(Guid id, RecordRefundDto input)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var reference = input.Reference.Trim().ToUpperInvariant();
        var reason = input.Reason.Trim();
        if (input.Amount <= 0 || decimal.Truncate(input.Amount) != input.Amount ||
            reference.Length is < 3 or > 100 || reason.Length is < 3 or > 500)
            return BadRequest(new { message = "Nhập số tiền nguyên dương, mã chứng từ và lý do hoàn tiền." });

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var payment = await _db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id);
            if (payment is null) return NotFound();
            if (payment.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin))
                return Forbid();
            var booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == payment.BookingId);
            if (booking is null) return NotFound();
            if (User.IsInRole(UserRoles.Staff) && !BookingAccess.IsAssigned(booking, User)) return Forbid();
            if (payment.Status != "Success" || booking.Status is not ("Completed" or "Cancelled"))
                return Conflict(new { message = "Chỉ ghi hoàn tiền cho giao dịch đã thu của đơn đã kết thúc." });

            if (await PaymentAccounting.HasUnresolvedRefundAsync(_db, id))
                return Conflict(new { message = "Yêu cầu hoàn tiền cũ đang chờ đối soát." });
            var refunded = await PaymentAccounting.RefundedAsync(_db, id);
            if (input.Amount > payment.Amount - refunded || input.Amount > await RefundSettlement.RemainingSettlementAsync(_db, booking))
                return Conflict(new { message = "Số tiền hoàn vượt phần tiền đã thu còn lại." });

            var refund = new Refund
            {
                PaymentId = id, Amount = input.Amount, Reason = reason, Reference = reference, Status = "Success"
            };
            _db.Refunds.Add(refund);
            _db.AuditLogs.Add(new AuditLog { ActorId = actor, Action = "RecordRefund", EntityName = nameof(Refund), EntityId = refund.Id.ToString() });
            _publisher.Add(booking.CustomerId, "payment", "Đã ghi nhận hoàn tiền",
                $"Đã ghi nhận hoàn {input.Amount:N0} VND cho đơn {booking.Id}.");
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { refund.Id });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex) ||
            ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Mã chứng từ đã được ghi nhận hoặc giao dịch vừa thay đổi." });
        }
    }

    // Xác nhận thủ công tiền mặt / chuyển khoản
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var p = await _db.Payments.FindAsync(id);
            if (p == null) return NotFound(new { message = "Không tìm thấy giao dịch." });
            if (p.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin))
                return Forbid();
            var booking = await _db.Bookings.FindAsync(p.BookingId);
            if (booking == null || booking.Status is ("Cancelled" or "Completed"))
                return BadRequest(new { message = "Đơn thuê không hợp lệ." });
            if (User.IsInRole(UserRoles.Staff) && !BookingAccess.IsAssigned(booking, User)) return Forbid();
            if (!(p.Method is "Cash" or "BankTransfer") || p.Status != "Pending")
                return BadRequest(new { message = "Giao dịch không ở trạng thái có thể xác nhận." });
            if (await _db.Refunds.AnyAsync(r => r.PaymentId == p.Id && (r.Status == "PendingGateway" || r.Status == "QueuedGateway" || r.Status == "Success")))
                return Conflict(new { message = "Giao dịch đã có yêu cầu hoàn tiền." });
            var limit = await ReturnSettlement.LockedTotalAsync(_db, booking) ?? booking.AmountDue;
            if (await PaidAsync(p.BookingId) + p.Amount > limit)
                return BadRequest(new { message = "Số tiền vượt quá tổng đơn." });
            p.Status = "Success";
            p.PaidAt = DateTime.UtcNow;
            _publisher.Add(booking.CustomerId, "payment", "Thanh toán thành công", $"Đã xác nhận giao dịch {p.Id} với số tiền {p.Amount:N0} VND.");
            await _db.SaveChangesAsync();

            await transaction.CommitAsync();
            return Ok(new { p.Id, p.Status });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Giao dịch vừa thay đổi. Vui lòng tải lại." });
        }
    }

    // POST /payments - khách thanh toán đơn đã được xác nhận
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public async Task<IActionResult> Create(PaymentCreateDto dto)
    {
        if (dto.Method is not ("Cash" or "BankTransfer"))
            return BadRequest(new { message = "Phương thức không hợp lệ." });
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
        var booking = await _db.Bookings.FindAsync(dto.BookingId);
        var currentUserId = GetCurrentUserId();
        if (booking == null || currentUserId is null || booking.CustomerId != currentUserId.Value)
            return NotFound(new { message = "Không tìm thấy đơn thuê." });
        if (booking.Status is not ("Confirmed" or "Active" or "InProgress" or "ReturnRequested"))
            return BadRequest(new { message = "Đơn chưa được xác nhận hoặc đã kết thúc." });

        var lockedTotal = await ReturnSettlement.LockedTotalAsync(_db, booking);
        if (booking.Status != "Confirmed" && (booking.Status != "ReturnRequested" || lockedTotal is null))
            return Conflict(new { message = "Phí gia hạn sẽ được thanh toán sau khi nhân viên lưu kiểm tra trả xe." });

        if (await _db.Payments.AnyAsync(x => x.BookingId == booking.Id && (x.Status == "Pending" || x.Status == "Verified")))
            return Conflict(new { message = "Bạn đã có khoản thanh toán đang chờ xác nhận hoặc đối soát." });

        if (booking.Status == "Confirmed" && booking.PickupAppointmentAt is null)
        {
            if (dto.PickupAppointmentAt is not DateTimeOffset appointment)
                return BadRequest(new { message = "Vui lòng chọn giờ nhận xe." });
            var utc = appointment.UtcDateTime;
            var local = utc.AddHours(7);
            if (utc <= DateTime.UtcNow || utc < booking.PickupDate || utc >= booking.ReturnDate ||
                local.Date != booking.PickupDate.AddHours(7).Date ||
                local.TimeOfDay < TimeSpan.FromHours(8) || local.TimeOfDay > TimeSpan.FromHours(17) ||
                local.Minute % 30 != 0 || local.Second != 0 || local.Ticks % TimeSpan.TicksPerSecond != 0)
                return BadRequest(new { message = "Chọn giờ nhận xe hợp lệ trong ngày nhận, từ 08:00 đến 17:00." });
            booking.PickupAppointmentAt = utc;
        }
        var paid = await PaidAsync(booking.Id);
        var remaining = (lockedTotal ?? booking.AmountDue) - paid;
        if (remaining <= 0) return BadRequest(new { message = "Đơn đã thanh toán đủ." });
        var deposit = Booking.CalculateDeposit(booking.TotalAmount);
        var amount = lockedTotal.HasValue || booking.DepositAmount.HasValue || dto.PayFull || paid > 0 || deposit <= 0 ? remaining : deposit;

        var contract = await _db.Contracts.FirstOrDefaultAsync(x => x.BookingId == booking.Id);
        var payment = new Payment
        {
            BookingId = booking.Id, ContractId = contract?.Id, Amount = amount, Method = dto.Method
        };
        payment.TransactionCode = payment.Id.ToString("N");
        _db.Payments.Add(payment);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { paymentId = payment.Id, paymentUrl = (string?)null });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Giao dịch vừa thay đổi. Hãy tải lại và thử tiếp." });
        }
    }

    private Guid? GetCurrentUserId() => Common.UserId(User);

    private Task<decimal> PaidAsync(Guid bookingId) => PaymentAccounting.PaidAsync(_db, bookingId);

}
