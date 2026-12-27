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
        var orders = _db.Bookings.AsNoTracking().Where(b => b.CreatedAt >= from && b.CreatedAt < to);
        var pending = await _db.Bookings.CountAsync(b => b.Status == "Pending");
        var renting = await _db.Bookings.Where(b => BookingSchedule.ActiveRentalStatuses.Contains(b.Status))
            .Select(b => b.CarId).Distinct().CountAsync();
        var availableCars = await _db.Cars.CountAsync(c => c.Status == "Available");
        var totalCars = await _db.Cars.CountAsync(c => c.Status != "Inactive");
        var pendingExt = await _db.RentalExtensions.CountAsync(e => e.Status == "Pending");
        var openSupport = await _db.SupportRequests.CountAsync(s => s.Status != "Closed" && s.Status != "Resolved");
        var revenueMonth = await _db.Payments
            .Where(p => p.Status == "Success" && p.PaidAt >= monthStart && p.PaidAt <= now)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;
        var paymentRows = await _db.Payments.AsNoTracking()
            .Where(p => p.Status == "Success" && p.PaidAt >= from && p.PaidAt < to && p.PaidAt <= now)
            .Select(p => new { p.PaidAt, p.Amount }).ToListAsync();
        // Return fees are retained from the deposit already collected, not new cash receipts.
        var feeStart = from < monthStart ? from : monthStart;
        var feeRows = await (from r in _db.CarHandoverRecords.AsNoTracking()
            join booking in _db.Bookings.AsNoTracking() on r.BookingId equals booking.Id
            where r.RecordType == "Return" && booking.Status == "Completed"
                && r.RecordedAt >= feeStart && r.RecordedAt < to && r.RecordedAt <= now
            select new { r.RecordedAt, r.LateFee, r.DamageFee, Deposit = booking.DepositAmount ?? 0m })
            .ToListAsync();
        var periodFees = feeRows.Where(r => r.RecordedAt >= from).ToList();
        var monthFees = feeRows.Where(r => r.RecordedAt >= monthStart).ToList();
        var lateFees = periodFees.Sum(r => r.LateFee);
        var damageFees = periodFees.Sum(r => r.DamageFee);
        var retainedFees = periodFees.Sum(r => Math.Min(Math.Max(0m, r.Deposit), r.LateFee + r.DamageFee));
        var dailyTotals = paymentRows.GroupBy(p => p.PaidAt!.Value.AddHours(7).Date)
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
        var latestPending = await _db.Bookings.AsNoTracking().Where(b => b.Status == "Pending")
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
            lateFees, damageFees, retainedFees,
            feesNotCoveredByDeposit = Math.Max(0m, lateFees + damageFees - retainedFees),
            retainedFeesThisMonth = monthFees.Sum(r => Math.Min(Math.Max(0m, r.Deposit), r.LateFee + r.DamageFee)),
            dailyRevenue, bookingStatuses, topCars, recentOrders
        });
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("session")]
    public IActionResult Session() => Ok(new { role = UserRoles.Admin, isAdmin = true });
}
