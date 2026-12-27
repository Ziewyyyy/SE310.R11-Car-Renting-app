using System.Text.Json;
using CarRentalAPI.Services;
using CarRentalAPI.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using CarRentalAPI.Models;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("admin/reports")]
[Authorize(Roles = UserRoles.Admin)]
public class ReportsController : ControllerBase
{
    private readonly AppDbContext _db;
    public ReportsController(AppDbContext db) => _db = db;

    // Báo cáo chỉ dành cho quản trị viên.
    [HttpGet]
    public async Task<IActionResult> Reports([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var f = Common.Utc(from ?? DateTime.UtcNow.AddMonths(-6));
        var t = Common.Utc(to ?? DateTime.UtcNow);
        if (f > t || t - f > TimeSpan.FromDays(366))
            return BadRequest(new { message = "Chọn khoảng báo cáo hợp lệ, tối đa 366 ngày." });

        return Ok(await BuildReportAsync(f, t));
    }

    public record SaveReportRequest(DateTime From, DateTime To);
    [HttpPost]
    public async Task<IActionResult> SaveReport(SaveReportRequest input)
    {
        if (Common.UserId(User) is not Guid actor) return Unauthorized();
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

    [HttpGet("saved")]
    public async Task<IActionResult> SavedReports() => Ok(await _db.Reports.AsNoTracking()
        .Where(r => r.ReportType == "RentalOperations")
        .OrderByDescending(r => r.CreatedAt).Take(100)
        .Select(r => new { r.Id, r.CreatedAt, Creator = _db.Users
            .Where(u => u.Id == r.CreatedById).Select(u => u.FullName).FirstOrDefault() })
        .ToListAsync());

    [HttpGet("saved/{id:guid}")]
    public async Task<IActionResult> SavedReport(Guid id)
    {
        var report = await _db.Reports.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.ReportType == "RentalOperations");
        return report is null ? NotFound() : Content(report.Content, "application/json");
    }

    [HttpGet("saved/{id:guid}/export")]
    public async Task<IActionResult> ExportReport(Guid id)
    {
        if (Common.UserId(User) is not Guid actor) return Unauthorized();
        var report = await _db.Reports.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.ReportType == "RentalOperations");
        if (report is null) return NotFound();
        var pdf = ReportPdfRenderer.Render(report.Content, report.CreatedAt);
        _db.AuditLogs.Add(new AuditLog
        {
            ActorId = actor, Action = "Export", EntityName = nameof(Report), EntityId = id.ToString()
        });
        await _db.SaveChangesAsync();
        return File(pdf, "application/pdf", $"rento-report-{id}.pdf");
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
