using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Npgsql;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace CarRentalAPI.Controllers;

public record ExtensionCreateDto(Guid BookingId, DateTime NewReturnDate);
public record ExtensionReviewDto(bool Approve);

[ApiController]
[Route("rental-extensions")]
public class RentalExtensionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly NotificationPublisher _publisher;

    public RentalExtensionsController(AppDbContext db, NotificationPublisher publisher)
    {
        _db = db;
        _publisher = publisher;
    }

    // GET /rental-extensions?status=Pending  (Staff, Admin)
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var q = from e in _db.RentalExtensions.AsNoTracking()
                join b in _db.Bookings on e.BookingId equals b.Id
                where status == null || e.Status == status
                orderby e.RequestedAt descending
                select new
                {
                    e.Id, e.BookingId, e.NewReturnDate, e.ExtraAmount, e.Status, e.RequestedAt,
                    CurrentReturnDate = b.ReturnDate,
                    CustomerName = b.Customer.FullName, CarName = b.Car.Name
                };
        return Ok(await q.ToListAsync());
    }

    // GET /rental-extensions/booking/{bookingId}  - khách xem các yêu cầu của đơn mình
    [Authorize]
    [HttpGet("booking/{bookingId:guid}")]
    public async Task<IActionResult> GetByBooking(Guid bookingId) 
    {
        var booking = await _db.Bookings.FindAsync(bookingId);
        if (booking is null) return NotFound();

        if (!CanView(booking.CustomerId)) return Forbid();

        var extensions = await _db.RentalExtensions
            .AsNoTracking()
            .Where(e => e.BookingId == bookingId)
            .OrderByDescending(e => e.RequestedAt)
            .ToListAsync();

        return Ok(extensions);
    }   
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public Task<IActionResult> Create(ExtensionCreateDto dto) => InTransactionAsync(async () =>
    {
        if (GetCurrentUserId() is not Guid userId) return Unauthorized();
        var booking = await _db.Bookings.Include(b => b.Car)
            .FirstOrDefaultAsync(b => b.Id == dto.BookingId && b.CustomerId == userId);
        if (booking is null) return NotFound(new { message = "Không tìm thấy đơn thuê của bạn." });

        var newDate = Common.Utc(dto.NewReturnDate);
        var error = await ValidateExtensionAsync(booking, newDate);
        if (error is not null) return Conflict(new { message = error });
        if (await _db.RentalExtensions.AnyAsync(e => e.BookingId == booking.Id && e.Status == "Pending"))
            return Conflict(new { message = "Đơn này đang có yêu cầu gia hạn chờ duyệt." });

        var extraDays = (int)Math.Ceiling((newDate - booking.ReturnDate).TotalDays);
        var extension = new RentalExtension
        {
            BookingId = booking.Id,
            NewReturnDate = newDate,
            ExtraAmount = extraDays * booking.Car.PricePerDay,
            Status = "Pending"
        };
        _db.RentalExtensions.Add(extension);
        return Created($"/rental-extensions/{extension.Id}", new { extension.Id, extension.ExtraAmount, extension.Status });
    });

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/review")]
    public Task<IActionResult> Review(Guid id, ExtensionReviewDto dto) => InTransactionAsync(async () =>
    {
        var extension = await _db.RentalExtensions.FindAsync(id);
        if (extension is null) return NotFound();
        if (extension.Status != "Pending")
            return Conflict(new { message = "Yêu cầu này đã được xử lý." });
        var booking = await _db.Bookings.FindAsync(extension.BookingId);
        if (booking is null) return NotFound();

        if (dto.Approve)
        {
            var error = await ValidateExtensionAsync(booking, extension.NewReturnDate);
            if (error is not null) return Conflict(new { message = error });
            var contract = await _db.Contracts.SingleOrDefaultAsync(c => c.BookingId == booking.Id && c.Status == "Active");
            if (contract is null) return Conflict(new { message = "Đơn thuê chưa có hợp đồng đang hiệu lực." });

            booking.ReturnDate = extension.NewReturnDate;
            booking.TotalAmount += extension.ExtraAmount;
            contract.EndDate = extension.NewReturnDate;
        }

        extension.Status = dto.Approve ? "Approved" : "Rejected";
        _publisher.Add(booking.CustomerId, "booking",
            dto.Approve ? "Đã duyệt gia hạn thuê xe" : "Yêu cầu gia hạn bị từ chối",
            dto.Approve
                ? $"Đơn {booking.Id} được gia hạn. Phí gia hạn {extension.ExtraAmount:N0} VND đã được cộng vào đơn. Vui lòng thanh toán số dư trước khi trả xe."
                : $"Yêu cầu gia hạn cho đơn {booking.Id} đã được xử lý.");
        return Ok(new { extension.Id, extension.Status });
    });

    private async Task<string?> ValidateExtensionAsync(Booking booking, DateTime newDate)
    {
        if (booking.Status is not ("Active" or "InProgress"))
            return "Chỉ gia hạn được đơn đang thuê.";
        if (newDate <= booking.ReturnDate || newDate <= DateTime.UtcNow)
            return "Ngày trả mới phải sau ngày trả hiện tại và còn ở tương lai.";

        var conflict = await _db.Bookings.AnyAsync(b => b.CarId == booking.CarId && b.Id != booking.Id &&
            (b.Status == "Pending" || b.Status == "Confirmed" || b.Status == "Active" ||
             b.Status == "InProgress" || b.Status == "ReturnRequested") &&
            b.PickupDate < newDate && b.ReturnDate > booking.ReturnDate);
        return conflict || await BookingSchedule.HasTestDriveAsync(_db, booking.CarId, booking.ReturnDate, newDate) ? "Xe đã có người đặt trong khoảng thời gian gia hạn." : null;
    }

    private async Task<IActionResult> InTransactionAsync(Func<Task<IActionResult>> action)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var result = await action();
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return result;
        }
        catch (Exception ex) when (ex is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure }
            || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
        {
            return Conflict(new { message = "Dữ liệu lịch thuê vừa thay đổi. Vui lòng tải lại và thử lại." });
        }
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
