using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record ContractCreateDto(Guid BookingId, decimal? DepositAmount);
public record ContractStatusDto(string Status);
public record ConfirmBookingContractDto(Guid BookingId);

[ApiController]
[Route("contracts")]
public partial class ContractsController : ControllerBase
{
    private static readonly string[] AllowedStatuses = { "Active", "Completed", "Cancelled" };
    private readonly AppDbContext _db;
    public ContractsController(AppDbContext db) => _db = db;

    // GET /contracts?status=  (Staff, Admin) - danh sách hợp đồng
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var q = from c in _db.Contracts.AsNoTracking()
                join b in _db.Bookings on c.BookingId equals b.Id
                where status == null || c.Status == status
                orderby c.SignedAt descending
                select new
                {
                    c.Id, c.BookingId, c.SignedAt, c.StartDate, c.EndDate, c.DepositAmount, c.Status,
                    CustomerName = b.Customer.FullName, CarName = b.Car.Name, b.TotalAmount,
                    HasSignedDocument = _db.BookingContractDocuments.Any(d => d.BookingId == b.Id && d.UploadedAt != null)
                };
        return Ok(await q.ToListAsync());
    }

    // GET /contracts/my - hợp đồng của khách đang đăng nhập
    [Authorize(Roles =UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        var q = from c in _db.Contracts.AsNoTracking()
                join b in _db.Bookings on c.BookingId equals b.Id
                where b.CustomerId == userId.Value
                orderby c.SignedAt descending
                select new
                {
                    c.Id, c.BookingId, c.SignedAt, c.StartDate, c.EndDate, c.DepositAmount, c.Status,
                    CustomerName = b.Customer.FullName, CarName = b.Car.Name, b.TotalAmount,
                    HasSignedDocument = _db.BookingContractDocuments.Any(d => d.BookingId == b.Id && d.UploadedAt != null)
                };
        return Ok(await q.ToListAsync());
    }

    // GET /contracts/{id}  (Owner, Staff, Admin)
    [Authorize]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var q = from c in _db.Contracts.AsNoTracking()
                join b in _db.Bookings on c.BookingId equals b.Id
                where c.Id == id
                select new
                {
                    c.Id, c.BookingId, c.SignedAt, c.StartDate, c.EndDate, c.DepositAmount, c.Status,
                    Booking = new { b.Id, b.PickupDate, b.ReturnDate, b.ActualReturnDate, b.TotalAmount, b.Status },
                    Customer = new { b.Customer.Id, b.Customer.FullName, b.Customer.Email, b.Customer.Phone },
                    Car = new { b.Car.Id, b.Car.Name, b.Car.LicensePlate, b.Car.PricePerDay }
                };
        var result = await q.FirstOrDefaultAsync();
        if (result != null && !CanView(result.Customer.Id)) return Forbid();
        return result == null ? NotFound(new { message = "Không tìm thấy hợp đồng." }) : Ok(result);
    }

    // GET /contracts/by-booking/{bookingId}  - khách xem hợp đồng của đơn
    [Authorize]
    [HttpGet("by-booking/{bookingId:guid}")]
    public async Task<IActionResult> GetByBooking(Guid bookingId)
    {
        var booking = await _db.Bookings.FindAsync(bookingId);
        if (booking == null) return NotFound();
        if (!CanView(booking.CustomerId)) return Forbid();
        var c = await _db.Contracts.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == bookingId);
        return c == null ? NotFound(new { message = "Đơn này chưa có hợp đồng." }) : Ok(c);
    }

    // POST /contracts/confirm-booking: chỉ xác nhận đơn, hợp đồng tạo sau khi khách thanh toán.
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("confirm-booking")]
    public async Task<IActionResult> ConfirmBooking(ConfirmBookingContractDto dto)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.FirstOrDefaultAsync(b => b.Id == dto.BookingId);
            if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê." });
            if (booking.Status != "Pending")
                return Conflict(new { message = "Chỉ xác nhận đơn đang ở trạng thái Chờ xác nhận." });
            var hasOverlap = await _db.Bookings.AnyAsync(b => b.Id != booking.Id && b.CarId == booking.CarId &&
                (b.Status == "Confirmed" || b.Status == "Active" || b.Status == "InProgress") &&
                b.PickupDate < booking.ReturnDate && b.ReturnDate > booking.PickupDate);
            if (hasOverlap)
                return Conflict(new { message = "Xe đã có đơn được xác nhận trùng thời gian thuê." });

            booking.Status = "Confirmed";
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { bookingId = booking.Id, bookingStatus = booking.Status });
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync();
            return Conflict(new { message = "Không thể xác nhận. Có thể đơn thuê đã được xử lý trước đó." });
        }
    }

    // POST /contracts  (Staff, Admin) - chỉ tạo cho đơn đã Confirmed
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost]
    public async Task<IActionResult> Create(ContractCreateDto dto)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var booking = await _db.Bookings.FindAsync(dto.BookingId);
        if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê." });
        if (booking.Status != "Confirmed")
            return BadRequest(new { message = "Chỉ tạo hợp đồng cho đơn đã được xác nhận (Confirmed)." });
        if (await _db.Contracts.AnyAsync(c => c.BookingId == dto.BookingId))
            return Conflict(new { message = "Đơn này đã có hợp đồng." });

        if (!await _db.CarHandoverRecords.AnyAsync(r => r.BookingId == booking.Id && r.RecordType == "Pickup"))
            return Conflict(new { message = "Phải lưu biên bản kiểm tra nhận xe trước khi giao xe và tạo hợp đồng." });

        var document = await _db.BookingContractDocuments.AsNoTracking()
            .Where(d => d.BookingId == booking.Id && d.SignedPdf != null)
            .Select(d => new { d.ContractId, d.UploadedAt }).SingleOrDefaultAsync();
        if (document?.UploadedAt == null)
            return Conflict(new { message = "Phải xuất hợp đồng và tải bản PDF đã ký lên trước khi giao xe." });

        // Mặc định cọc 20% tổng tiền, làm tròn đến nghìn đồng
        var deposit = booking.DepositAmount ?? Booking.CalculateDeposit(booking.TotalAmount);
        if (deposit < 0 || (!booking.DepositAmount.HasValue && deposit > booking.TotalAmount))
            return BadRequest(new { message = "Tiền cọc không hợp lệ." });

        var payments = await _db.Payments.Where(p => p.BookingId == booking.Id).ToListAsync();
        var paid = payments.Where(p => p.Status == "Success").Sum(p => p.Amount);
        // Only confirmed Success transactions qualify; Pending/Verified alone never do.
        var required = booking.AmountDue;
        if (paid <= 0 || paid < required)
            return Conflict(new { message = $"Chưa xác nhận đủ thanh toán. Còn thiếu {Math.Max(0, required - paid):N0} VND." });

        var car = await _db.Cars.FindAsync(booking.CarId);
        if (car == null) return NotFound(new { message = "Không tìm thấy xe." });
        if (car.Status != "Available" || await _db.Bookings.AnyAsync(b => b.Id != booking.Id && b.CarId == booking.CarId && (b.Status == "Active" || b.Status == "InProgress" || b.Status == "ReturnRequested")))
            return Conflict(new { message = "Xe hiện không sẵn sàng bàn giao." });
        car.Status = "Rented";
        var contract = new Contract
        {
            Id = document.ContractId,
            BookingId = booking.Id,
            SignedAt = document.UploadedAt.Value,
            StartDate = booking.PickupDate,
            EndDate = booking.ReturnDate,
            DepositAmount = deposit,
            Status = "Active"
        };
        _db.Contracts.Add(contract);
        booking.Status = "Active";
        foreach (var p in payments) p.ContractId = contract.Id;
        try
        {
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception ex) when (ex is DbUpdateException || CarRentalAPI.Services.BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn vừa được xử lý. Hãy tải lại." });
        }
        return Created($"/contracts/{contract.Id}", new { contract.Id, contract.DepositAmount, contract.Status });
    }

    // PATCH /contracts/{id}/status  (Staff, Admin) - cập nhật hợp đồng
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, ContractStatusDto dto)
    {
        if (!AllowedStatuses.Contains(dto.Status))
            return BadRequest(new { message = $"Trạng thái hợp lệ: {string.Join(", ", AllowedStatuses)}" });
        var c = await _db.Contracts.FindAsync(id);
        if (c == null) return NotFound(new { message = "Không tìm thấy hợp đồng." });
        if (dto.Status == "Completed")
        {
            var booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == c.BookingId);
            if (booking?.Status != "Completed")
                return Conflict(new { message = "Dùng luồng trả xe để kiểm tra số dư và hoàn tất hợp đồng." });
        }
        c.Status = dto.Status;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private Guid? GetCurrentUserId()
    {
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(userId, out var customerId) ? customerId : null;
    }

    private bool CanView(Guid customerId) =>
        User.IsInRole(UserRoles.Admin) || User.IsInRole(UserRoles.Staff) ||
        GetCurrentUserId() == customerId;
}

