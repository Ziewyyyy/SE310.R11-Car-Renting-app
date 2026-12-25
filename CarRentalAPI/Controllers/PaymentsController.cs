using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record PaymentCreateDto(Guid BookingId, string Method, bool PayFull);
public record RecordRefundDto(decimal Amount, string Reference, string Reason);

[ApiController]
[Route("payments")]
public class PaymentsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly NotificationPublisher _publisher;
    public PaymentsController(AppDbContext db, NotificationPublisher publisher)
    {
        _db = db;
        _publisher = publisher;
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var rows = await (from p in _db.Payments.AsNoTracking()
                          join b in _db.Bookings on p.BookingId equals b.Id
                          orderby p.PaidAt descending
                          select new
                          {
                              p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, p.Status,
                              p.TransactionCode, CustomerName = b.Customer.FullName, BookingStatus = b.Status,
                              RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                                  .Sum(r => (decimal?)r.Amount) ?? 0m
                          }).ToListAsync();
        return Ok(rows);
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        var rows = await (from p in _db.Payments.AsNoTracking()
                          join b in _db.Bookings on p.BookingId equals b.Id
                          where b.CustomerId == userId.Value
                          orderby p.PaidAt descending
                          select new
                          {
                              p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, p.Status,
                              p.TransactionCode, CarName = b.Car.Name,
                              RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                                  .Sum(r => (decimal?)r.Amount) ?? 0m
                          }).ToListAsync();
        return Ok(rows);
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
            if (payment.Status != "Success" || booking?.Status is not ("Completed" or "Cancelled"))
                return Conflict(new { message = "Chỉ ghi hoàn tiền cho giao dịch đã thu của đơn đã kết thúc." });

            var refunded = await _db.Refunds.Where(r => r.PaymentId == id && r.Status == "Success")
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;
            if (input.Amount > payment.Amount - refunded)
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
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex) ||
            ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Mã chứng từ đã được ghi nhận hoặc giao dịch vừa thay đổi." });
        }
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var payment = await _db.Payments.FindAsync(id);
        if (payment is null) return NotFound(new { message = "Không tìm thấy giao dịch." });
        if (payment.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin))
            return Forbid();
        if (payment.Method is not ("Cash" or "BankTransfer") || payment.Status != "Pending")
            return BadRequest(new { message = "Chỉ hỗ trợ xác nhận giao dịch tiền mặt hoặc chuyển khoản đang chờ." });
        var booking = await _db.Bookings.FindAsync(payment.BookingId);
        if (booking is null || booking.Status == "Cancelled")
            return BadRequest(new { message = "Đơn thuê không hợp lệ." });
        if (await _db.Refunds.AnyAsync(r => r.PaymentId == payment.Id && r.Status == "Success"))
            return Conflict(new { message = "Giao dịch đã được hoàn tiền." });
        if (await PaidAsync(payment.BookingId) + payment.Amount > booking.AmountDue)
            return BadRequest(new { message = "Số tiền vượt quá tổng đơn." });
        payment.Status = "Success";
        payment.PaidAt ??= DateTime.UtcNow;
        _publisher.Add(booking.CustomerId, "payment", "Thanh toán thành công",
            $"Đã xác nhận giao dịch {payment.Id} với số tiền {payment.Amount:N0} VND.");
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(new { payment.Id, payment.Status });
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public async Task<IActionResult> Create(PaymentCreateDto dto)
    {
        if (dto.Method == "VNPay")
            return Conflict(new { message = "Chức năng thanh toán VNPay hiện chưa được cấu hình. Vui lòng chọn thanh toán tiền mặt." });
        if (dto.Method is not ("Cash" or "BankTransfer"))
            return BadRequest(new { message = "Phương thức thanh toán không hợp lệ." });

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.FindAsync(dto.BookingId);
            var userId = GetCurrentUserId();
            if (booking is null || userId is null || booking.CustomerId != userId.Value)
                return NotFound(new { message = "Không tìm thấy đơn thuê." });
            if (booking.Status is not ("Confirmed" or "Active" or "InProgress" or "ReturnRequested"))
                return BadRequest(new { message = "Đơn chưa được xác nhận hoặc đã kết thúc." });

            if (await _db.Payments.AnyAsync(p => p.BookingId == booking.Id && p.Status == "Pending"))
                return Conflict(new { message = "Đơn đã có giao dịch đang chờ xác nhận." });
            var remaining = booking.AmountDue - await PaidAsync(booking.Id);
            if (remaining <= 0) return BadRequest(new { message = "Đơn đã thanh toán đủ." });

            var payment = new Payment
            {
                BookingId = booking.Id,
                ContractId = (await _db.Contracts.FirstOrDefaultAsync(c => c.BookingId == booking.Id))?.Id,
                Amount = remaining,
                Method = dto.Method,
                Status = "Pending"
            };
            _db.Payments.Add(payment);
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { paymentId = payment.Id, paymentUrl = (string?)null });
        }
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Giao dịch vừa thay đổi. Hãy tải lại và thử tiếp." });
        }
    }

    private Guid? GetCurrentUserId()
    {
        var value = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(value, out var id) ? id : null;
    }

    private async Task<decimal> PaidAsync(Guid bookingId) =>
        await _db.Payments.Where(x => x.BookingId == bookingId && x.Status == "Success")
            .SumAsync(x => (decimal?)x.Amount) ?? 0m;
}
