using System.Security.Claims;
using System.Text.Json;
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
    public async Task<IActionResult> Dashboard()
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var pending = await _db.Bookings.CountAsync(b => b.Status == "Pending");
        var renting = await _db.Bookings.CountAsync(b => b.Status == "Confirmed" && b.ActualReturnDate == null
                                                          && b.PickupDate <= now);
        var availableCars = await _db.Cars.CountAsync(c => c.Status == "Available");
        var totalCars = await _db.Cars.CountAsync(c => c.Status != "Inactive");
        var pendingExt = await _db.RentalExtensions.CountAsync(e => e.Status == "Pending");
        var openSupport = await _db.SupportRequests.CountAsync(s => s.Status != "Closed" && s.Status != "Resolved");
        var revenueMonth = await _db.Payments
            .Where(p => p.Status == "Success" && p.PaidAt >= monthStart)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        var latestPending = await _db.Bookings.AsNoTracking().Where(b => b.Status == "Pending")
            .OrderBy(b => b.PickupDate).Take(5)
            .Select(b => new
            {
                b.Id, CustomerName = b.Customer.FullName, CarName = b.Car.Name,
                b.PickupDate, b.ReturnDate, b.TotalAmount
            }).ToListAsync();

        return Ok(new
        {
            pendingBookings = pending,
            rentingCars = renting,
            availableCars,
            totalCars,
            pendingExtensions = pendingExt,
            openSupportRequests = openSupport,
            revenueThisMonth = revenueMonth,
            latestPendingBookings = latestPending
        });
    }

    [HttpGet("session")]
    public IActionResult Session() => Ok(new { isAdmin = User.IsInRole(UserRoles.Admin) });

    // Staff and administrators can view a live operations report.
    [HttpGet("reports")]
    public async Task<IActionResult> Reports([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var f = Common.Utc(from ?? DateTime.UtcNow.AddMonths(-6));
        var t = Common.Utc(to ?? DateTime.UtcNow);
        if (f > t || t - f > TimeSpan.FromDays(366))
            return BadRequest(new { message = "Chọn khoảng báo cáo hợp lệ, tối đa 366 ngày." });

        return Ok(await BuildReportAsync(f, t));
    }

    public record SaveReportRequest(DateTime From, DateTime To);

    [HttpPost("reports")]
    public async Task<IActionResult> SaveReport(SaveReportRequest input)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Unauthorized();
        var from = Common.Utc(input.From);
        var to = Common.Utc(input.To);
        if (from > to || to - from > TimeSpan.FromDays(366))
            return BadRequest(new { message = "Chọn khoảng báo cáo hợp lệ, tối đa 366 ngày." });

        var report = new Report
        {
            CreatedById = actor,
            ReportType = "RentalOperations",
            Content = JsonSerializer.Serialize(await BuildReportAsync(from, to))
        };
        _db.Reports.Add(report);
        await _db.SaveChangesAsync();
        return Ok(new { report.Id });
    }

    [HttpGet("reports/saved")]
    public async Task<IActionResult> SavedReports() => Ok(await _db.Reports.AsNoTracking()
        .Where(r => r.ReportType == "RentalOperations")
        .OrderByDescending(r => r.CreatedAt).Take(100)
        .Select(r => new { r.Id, r.CreatedAt, Creator = _db.Users
            .Where(u => u.Id == r.CreatedById).Select(u => u.FullName).FirstOrDefault() })
        .ToListAsync());

    [HttpGet("reports/saved/{id:guid}")]
    public async Task<IActionResult> SavedReport(Guid id)
    {
        var report = await _db.Reports.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.ReportType == "RentalOperations");
        return report is null ? NotFound() : Content(report.Content, "application/json");
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("reports/saved/{id:guid}/export")]
    public async Task<IActionResult> ExportReport(Guid id)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Unauthorized();
        var report = await _db.Reports.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.ReportType == "RentalOperations");
        if (report is null) return NotFound();
        _db.AuditLogs.Add(new AuditLog
        {
            ActorId = actor, Action = "Export", EntityName = nameof(Report), EntityId = id.ToString()
        });
        await _db.SaveChangesAsync();
        return File(System.Text.Encoding.UTF8.GetBytes(report.Content), "application/json", $"rento-report-{id}.json");
    }

    private async Task<object> BuildReportAsync(DateTime f, DateTime t)
    {

        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.Status == "Success" && p.PaidAt >= f && p.PaidAt <= t)
            .Select(p => new { p.PaidAt, p.Amount }).ToListAsync();

        var revenueByMonth = payments
            .GroupBy(p => new { p.PaidAt!.Value.Year, p.PaidAt.Value.Month })
            .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g => new { month = $"{g.Key.Year}-{g.Key.Month:00}", revenue = g.Sum(x => x.Amount) })
            .ToList();

        var bookingsByStatus = await _db.Bookings.AsNoTracking()
            .Where(b => b.CreatedAt >= f && b.CreatedAt <= t)
            .GroupBy(b => b.Status)
            .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();

        var topCars = await _db.Bookings.AsNoTracking()
            .Where(b => b.Status != "Cancelled" && b.Status != "Rejected" && b.CreatedAt >= f && b.CreatedAt <= t)
            .GroupBy(b => new { b.CarId, b.Car.Name })
            .Select(g => new { carId = g.Key.CarId, name = g.Key.Name, bookings = g.Count(), amount = g.Sum(b => b.TotalAmount) })
            .OrderByDescending(x => x.bookings).Take(5).ToListAsync();

        return new
        {
            from = f, to = t,
            totalRevenue = payments.Sum(p => p.Amount),
            revenueByMonth, bookingsByStatus, topCars
        };
    }
}
