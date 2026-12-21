using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("admin/customers")]
[Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
public class AdminCustomersController : ControllerBase
{
    private readonly AppDbContext _db;
    public AdminCustomersController(AppDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var data = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRoles.Customer)
            .Select(u => new
            {
                u.Id, Name = u.FullName, u.Email, u.Phone, u.Address,
                u.EmailConfirmed,
                OrderCount = _db.Bookings.Count(b => b.CustomerId == u.Id),
                TotalSpent = _db.Bookings.Where(b => b.CustomerId == u.Id && b.Status != "Cancelled")
                    .Sum(b => (decimal?)b.TotalAmount) ?? 0m,
                LastOrderDate = _db.Bookings.Where(b => b.CustomerId == u.Id)
                    .Max(b => (DateTime?)b.CreatedAt)
            })
            .OrderBy(u => u.Name)
            .ToListAsync();
        return Ok(data);
    }

    [HttpGet("{id:guid}/bookings")]
    public async Task<IActionResult> GetBookings(Guid id)
    {
        var exists = await _db.Users.AnyAsync(u => u.Id == id && u.Role == UserRoles.Customer);
        if (!exists) return NotFound(new { message = "Không tìm thấy khách hàng." });
        var data = await _db.Bookings.AsNoTracking().Where(b => b.CustomerId == id)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new { b.Id, b.CreatedAt, b.PickupDate, b.ReturnDate, b.TotalAmount,
                b.Status, CarName = b.Car.Name, LicensePlate = b.Car.LicensePlate })
            .ToListAsync();
        return Ok(data);
    }
}
