using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CarRentalAPI.Data;

namespace CarRentalAPI.Controllers;

public partial class BookingsController
{
    public sealed record AssignBookingStaffDto(Guid StaffId);

    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("assignment-staff")]
    public async Task<IActionResult> AssignmentStaff() => Ok(await _db.Users.AsNoTracking()
        .Where(u => u.Role == UserRoles.Staff && !u.IsDisabled)
        .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync());

    // Exception path only: historical orders without a recorded confirmer or
    // disabled employee accounts. An active staff member cannot be replaced.
    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("{id:guid}/assign-staff")]
    public async Task<IActionResult> AssignStaff(Guid id, AssignBookingStaffDto input)
    {
        if (GetCurrentUserId() is not Guid adminId) return Unauthorized();
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            if (!await _db.Users.AnyAsync(u => u.Id == input.StaffId && u.Role == UserRoles.Staff && !u.IsDisabled))
                return BadRequest(new { message = "Chọn nhân viên đang hoạt động." });
            var booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
            if (booking is null) return NotFound();
            var changed = await _db.Bookings.Where(b => b.Id == id && b.Status != "Pending" && b.Status != "Cancelled" &&
                (b.AssignedStaffId == null || _db.Users.Any(u => u.Id == b.AssignedStaffId && u.IsDisabled)))
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.AssignedStaffId, (Guid?)input.StaffId));
            if (changed == 0)
                return Conflict(new { message = "Chỉ phân công đơn cũ chưa có người phụ trách hoặc thay nhân viên đã bị khóa." });
            await BookingAccess.SyncTicketsAsync(_db, id, booking.CustomerId, input.StaffId);
            _db.AuditLogs.Add(new AuditLog { ActorId = adminId, Action = $"AssignStaff:{input.StaffId}", EntityName = nameof(Booking), EntityId = id.ToString() });
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Phân công vừa thay đổi. Vui lòng tải lại." });
        }
    }
}
