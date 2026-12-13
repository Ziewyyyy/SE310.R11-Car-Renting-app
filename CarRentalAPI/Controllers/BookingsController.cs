using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record BookingCreateDto(Guid CarId, DateTime PickupDate, DateTime ReturnDate);
public record BookingStatusDto(string Status);

[ApiController]
[Route("bookings")]
public class BookingsController : ControllerBase
{
    private readonly AppDbContext _db;
    public BookingsController(AppDbContext db) => _db = db;

    // Khách hàng tạo đơn; CustomerId luôn lấy từ JWT, không nhận từ client.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public async Task<IActionResult> Create(BookingCreateDto dto)
    {
        var currentUserId = GetCurrentUserId();
        if (!currentUserId.HasValue) return Unauthorized();

        var from = Common.Utc(dto.PickupDate);
        var to = Common.Utc(dto.ReturnDate);
        if (to <= from) return BadRequest(new { message = "Ngày trả xe phải sau ngày nhận xe." });
        if (from.Date < DateTime.UtcNow.Date) return BadRequest(new { message = "Ngày nhận xe không thể ở quá khứ." });

        var car = await _db.Cars.FirstOrDefaultAsync(c => c.Id == dto.CarId);
        if (car == null) return NotFound(new { message = "Không tìm thấy xe." });
        if (car.Status != "Available") return Conflict(new { message = "Xe hiện không sẵn sàng cho thuê." });

        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var overlap = await _db.Bookings.AnyAsync(b => b.CarId == dto.CarId &&
            (b.Status == "Pending" || b.Status == "Confirmed" || b.Status == "Active" || b.Status == "InProgress") &&
            b.PickupDate < to && b.ReturnDate > from);
        if (overlap) return Conflict(new { message = "Xe đã có người đặt trong khoảng thời gian này." });

        var days = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays));
        var booking = new Booking
        {
            CustomerId = currentUserId.Value,
            CarId = dto.CarId,
            PickupDate = from,
            ReturnDate = to,
            TotalAmount = car.PricePerDay * days,
            Status = "Pending"
        };
        _db.Bookings.Add(booking);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return Created($"/bookings/{booking.Id}", new { booking.Id, booking.TotalAmount, booking.Status });
    }

    // Khách hàng chỉ xem được đơn của chính mình.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var currentUserId = GetCurrentUserId();
        if (!currentUserId.HasValue) return Unauthorized();

        var list = await _db.Bookings.AsNoTracking()
            .Where(b => b.CustomerId == currentUserId.Value)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.PickupDate, b.ReturnDate, b.TotalAmount, b.Status, b.CreatedAt,
                CarId = b.CarId, CarName = b.Car.Name, LicensePlate = b.Car.LicensePlate,
                CustomerName = b.Customer.FullName, CustomerPhone = b.Customer.Phone,
                CustomerEmail = b.Customer.Email,
                PrimaryImage = _db.CarImages.Where(i => i.CarId == b.CarId)
                    .OrderByDescending(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault()
            }).ToListAsync();
        return Ok(list);
    }

    // Danh sách dành cho nhân viên/quản trị.
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var query = _db.Bookings.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status);
        var list = await query.OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.PickupDate, b.ReturnDate, b.TotalAmount, b.Status, b.CreatedAt,
                CustomerId = b.CustomerId, CustomerName = b.Customer.FullName,
                Phone = b.Customer.Phone, Email = b.Customer.Email,
                CarId = b.CarId, CarName = b.Car.Name, PlateNumber = b.Car.LicensePlate
            }).ToListAsync();
        return Ok(list);
    }

    // Admin/nhân viên chỉ được chuyển Pending sang Confirmed hoặc Cancelled.
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, BookingStatusDto dto)
    {
        if (dto.Status is not ("Confirmed" or "Cancelled"))
            return BadRequest(new { message = "Trạng thái chỉ được là Confirmed hoặc Cancelled." });

        var booking = await _db.Bookings.Include(b => b.Car).FirstOrDefaultAsync(b => b.Id == id);
        if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê." });
        if (booking.Status != "Pending")
            return Conflict(new { message = "Chỉ đơn đang Chờ xác nhận mới được xử lý." });

        if (dto.Status == "Confirmed")
        {
            var overlap = await _db.Bookings.AnyAsync(b => b.Id != id && b.CarId == booking.CarId &&
                (b.Status == "Confirmed" || b.Status == "Active" || b.Status == "InProgress") &&
                b.PickupDate < booking.ReturnDate && b.ReturnDate > booking.PickupDate);
            if (overlap) return Conflict(new { message = "Xe đã được xác nhận cho đơn khác trong khoảng thời gian này." });
        }

        booking.Status = dto.Status;
        await _db.SaveChangesAsync();
        return Ok(new { booking.Id, booking.Status, message = dto.Status == "Confirmed" ? "Đã xác nhận đơn thuê." : "Đã từ chối đơn thuê." });
    }

    private Guid? GetCurrentUserId()
    {
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(userId, out var customerId) ? customerId : null;
    }
}
