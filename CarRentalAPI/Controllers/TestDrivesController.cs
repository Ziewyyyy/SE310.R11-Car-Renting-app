using System.Data;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("test-drives")]
[Authorize]
public class TestDrivesController(AppDbContext db, NotificationPublisher publisher) : ControllerBase
{
    public record ScheduleRequest(Guid CarId, DateTime ScheduledAt);
    public record ReviewRequest(string Status);

    private Guid? UserId => Common.UserId(User);

    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public async Task<IActionResult> Schedule(ScheduleRequest input)
    {
        if (UserId is not Guid customerId) return Unauthorized();
        var start = Common.Utc(input.ScheduledAt);
        if (start <= DateTime.UtcNow || start > DateTime.UtcNow.AddDays(60) ||
            start.Minute != 0 || start.Second != 0 || start.Ticks % TimeSpan.TicksPerSecond != 0 ||
            start.Hour is < 1 or > 10)
            return BadRequest(new { message = "Chọn lịch trong 60 ngày tới, đúng giờ từ 08:00 đến 17:00 (giờ Việt Nam)." });

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var car = await db.Cars.SingleOrDefaultAsync(c => c.Id == input.CarId);
            if (car is null || !car.AllowsTestDrive || car.Status != "Available")
                return NotFound(new { message = "Xe hiện không hỗ trợ lái thử." });

            var end = start.AddHours(1);
            var bookingConflict = await BookingSchedule.OverlappingBookings(db, start, end).AnyAsync(b => b.CarId == car.Id);
            var slotTaken = await BookingSchedule.OverlappingTestDrives(db, start, end)
                .AnyAsync(d => d.CarId == car.Id || d.CustomerId == customerId);
            if (bookingConflict || slotTaken)
                return Conflict(new { message = "Khung giờ đã có lịch. Vui lòng chọn giờ khác." });

            var drive = new TestDriveBooking
            {
                CarId = car.Id, CustomerId = customerId, ScheduledAt = start, Status = "Pending"
            };
            db.TestDriveBookings.Add(drive);
            publisher.Add(customerId, "test-drive", "Đã gửi đăng ký lái thử",
                $"Lịch lái thử {car.Name} lúc {start.AddHours(7):HH:mm dd/MM/yyyy} (giờ Việt Nam).");
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Created($"/test-drives/{drive.Id}", new { drive.Id, drive.Status });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Lịch xe vừa thay đổi. Vui lòng chọn lại khung giờ." });
        }
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("mine")]
    public async Task<IActionResult> Mine()
    {
        if (UserId is not Guid id) return Unauthorized();
        return Ok(await List(db.TestDriveBookings.Where(d => d.CustomerId == id)).ToListAsync());
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> All() => Ok(await List(db.TestDriveBookings).ToListAsync());

    private IQueryable<DriveRow> List(IQueryable<TestDriveBooking> query) =>
        from drive in query.AsNoTracking()
        join car in db.Cars on drive.CarId equals car.Id
        join user in db.Users on drive.CustomerId equals user.Id
        orderby drive.ScheduledAt descending
        select new DriveRow(drive.Id, car.Name, user.FullName, drive.ScheduledAt, drive.Status);

    private sealed record DriveRow(Guid Id, string CarName, string CustomerName, DateTime ScheduledAt, string Status);

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Review(Guid id, ReviewRequest input)
    {
        if (input.Status is not ("Confirmed" or "Rejected" or "Completed" or "Cancelled")) return BadRequest();
        var drive = await db.TestDriveBookings.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id);
        if (drive is null) return NotFound();
        if (input.Status == "Completed" && drive.ScheduledAt > DateTime.UtcNow)
            return Conflict(new { message = "Chỉ hoàn tất lịch sau giờ hẹn." });

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
        var expected = input.Status is "Confirmed" or "Rejected" ? "Pending" : "Confirmed";
        if (input.Status == "Confirmed")
        {
            if (drive.ScheduledAt <= DateTime.UtcNow)
                return Conflict(new { message = "Lịch đã qua." });
            var car = await db.Cars.SingleOrDefaultAsync(c => c.Id == drive.CarId);
            var end = drive.ScheduledAt.AddHours(1);
            if (car is null || !car.AllowsTestDrive || car.Status != "Available" ||
                await BookingSchedule.OverlappingBookings(db, drive.ScheduledAt, end).AnyAsync(b => b.CarId == drive.CarId) ||
                await BookingSchedule.OverlappingTestDrives(db, drive.ScheduledAt, end).AnyAsync(d => d.CarId == drive.CarId || d.CustomerId == drive.CustomerId))
                return Conflict(new { message = "Xe hoặc khung giờ không còn khả dụng." });
        }
        var updated = await db.TestDriveBookings.Where(d => d.Id == id && d.Status == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(d => d.Status, input.Status));
        if (updated == 0) return Conflict(new { message = "Lịch này đã được xử lý." });
        publisher.Add(drive.CustomerId, "test-drive", input.Status switch { "Confirmed" => "Đã xác nhận lịch lái thử", "Rejected" => "Lịch lái thử bị từ chối", "Completed" => "Đã hoàn tất lái thử", _ => "Lịch lái thử đã hủy" },
            $"Lịch lúc {drive.ScheduledAt.AddHours(7):HH:mm dd/MM/yyyy} (giờ Việt Nam).");
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return NoContent();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        { return Conflict(new { message = "Lịch vừa thay đổi. Vui lòng tải lại." }); }
    }
}
