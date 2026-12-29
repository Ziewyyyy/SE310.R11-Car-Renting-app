using CarRentalAPI.Services;
using CarRentalAPI.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using CarRentalAPI.Models;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("admin")]
[Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
public class AdminController : ControllerBase
{
    private readonly AppDbContext _db;
    public AdminController(AppDbContext db) => _db = db;

    // GET /admin/dashboard  (Staff, Admin)
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard([FromQuery] int days = 30)
    {
        if (days is not (1 or 7 or 30 or 90))
            return BadRequest(new { message = "Khoảng thống kê không hợp lệ." });

        // Business days use Vietnam time (UTC+7). Database timestamps remain UTC.
        var now = DateTime.UtcNow;
        var today = now.AddHours(7).Date;
        var from = today.AddDays(1 - days).AddHours(-7);
        var to = today.AddDays(1).AddHours(-7);
        var monthStart = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-7);
        var visibleBookings = BookingAccess.VisibleTo(_db.Bookings.AsNoTracking(), User, includePending: true);
        var orders = visibleBookings.Where(b => b.CreatedAt >= from && b.CreatedAt < to);
        var pending = await visibleBookings.CountAsync(b => b.Status == "Pending");
        var renting = await _db.Bookings.Where(b => BookingSchedule.ActiveRentalStatuses.Contains(b.Status))
            .Select(b => b.CarId).Distinct().CountAsync();
        var availableCars = await _db.Cars.CountAsync(c => c.Status == "Available");
        var totalCars = await _db.Cars.CountAsync(c => c.Status != "Inactive");
        var pendingExt = await _db.RentalExtensions.CountAsync(e => e.Status == "Pending" && visibleBookings.Any(b => b.Id == e.BookingId));
        var support = User.IsInRole(UserRoles.Staff) ? BookingAccess.StaffTickets(_db, Common.UserId(User)) : _db.SupportRequests.AsQueryable();
        var openSupport = await support.CountAsync(s => s.Status != "Closed" && s.Status != "Resolved");
        var start = from < monthStart ? from : monthStart;
        var entries = await OperationalRevenue.ReadAsync(_db, start, now.AddTicks(1));
        var revenueMonth = entries.Where(e => e.At >= monthStart).Sum(e => e.Amount);
        var paymentRows = entries.Where(e => e.At >= from && e.At < to).ToList();
        var dailyTotals = paymentRows.GroupBy(p => p.At.AddHours(7).Date)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));
        var dailyRevenue = Enumerable.Range(0, days).Select(i =>
        {
            var date = today.AddDays(i + 1 - days);
            return new { date = date.ToString("dd/MM"), revenue = dailyTotals.GetValueOrDefault(date) };
        }).ToList();
        var bookingStatuses = await orders.GroupBy(b => b.Status)
            .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();
        var topCars = await orders.Where(b => b.Status != "Cancelled" && b.Status != "Rejected")
            .GroupBy(b => new { b.CarId, b.Car.Name })
            .Select(g => new { name = g.Key.Name, count = g.Count() })
            .OrderByDescending(c => c.count).ThenBy(c => c.name).Take(5).ToListAsync();
        var recentOrders = await orders.OrderByDescending(b => b.CreatedAt).Take(20)
            .Select(b => new
            {
                b.Id, b.CreatedAt, CustomerName = b.Customer.FullName, CarName = b.Car.Name,
                Plate = b.Car.LicensePlate, b.PickupDate, b.ReturnDate, b.TotalAmount, b.Status
            }).ToListAsync();
        var latestPending = await visibleBookings.Where(b => b.Status == "Pending")
            .OrderBy(b => b.PickupDate).Take(5)
            .Select(b => new
            {
                b.Id, CustomerName = b.Customer.FullName, CarName = b.Car.Name,
                b.PickupDate, b.ReturnDate, b.TotalAmount
            }).ToListAsync();

        return Ok(new
        {
            pendingBookings = pending, rentingCars = renting, availableCars, totalCars,
            pendingExtensions = pendingExt, openSupportRequests = openSupport,
            revenueThisMonth = revenueMonth, latestPendingBookings = latestPending,
            newBookings = bookingStatuses.Sum(s => s.count), totalRevenue = paymentRows.Sum(p => p.Amount),
            dailyRevenue, bookingStatuses, topCars, recentOrders
        });
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("session")]
    public IActionResult Session() => Ok(new { role = UserRoles.Admin, isAdmin = true });
}
