using System.Security.Claims;
using CarRentalAPI.Controllers;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// The booking, not a client-supplied staff ID or the last person to edit a ticket,
// is the authority for all rental operations.
internal static class BookingAccess
{
    internal static IQueryable<Booking> ForStaff(IQueryable<Booking> bookings, Guid? staffId, bool includePending = false) =>
        bookings.Where(b => staffId.HasValue &&
            (b.AssignedStaffId == staffId || (includePending && b.AssignedStaffId == null && b.Status == "Pending")));

    internal static IQueryable<Booking> VisibleTo(IQueryable<Booking> bookings, ClaimsPrincipal user, bool includePending = false)
    {
        var actor = Common.UserId(user);
        if (actor is null) return bookings.Where(_ => false);
        if (user.IsInRole(UserRoles.Admin)) return bookings;
        if (user.IsInRole(UserRoles.Staff)) return ForStaff(bookings, actor, includePending);
        return bookings.Where(b => b.CustomerId == actor);
    }

    internal static bool IsAssigned(Booking booking, ClaimsPrincipal user) =>
        user.IsInRole(UserRoles.Staff) && Common.UserId(user) is Guid staffId && booking.AssignedStaffId == staffId;

    internal static bool CanRead(Booking booking, ClaimsPrincipal user) =>
        Common.UserId(user) is Guid actor &&
        (user.IsInRole(UserRoles.Admin) ||
         (user.IsInRole(UserRoles.Staff) ? booking.AssignedStaffId == actor : booking.CustomerId == actor));

    internal static IQueryable<Booking> OpenBookings(AppDbContext db, Guid customerId) =>
        db.Bookings.Where(b => b.CustomerId == customerId && BookingSchedule.ReservedStatuses.Contains(b.Status));

    // No reassignment through the support API. Unlinked old tickets are held back
    // while there is an ongoing rental, unless linked to the one unambiguous order.
    internal static IQueryable<SupportRequest> StaffTickets(AppDbContext db, Guid? staffId) =>
        db.SupportRequests.Where(s => staffId.HasValue &&
            (s.BookingId != null
                ? db.Bookings.Any(b => b.Id == s.BookingId && b.CustomerId == s.CustomerId && b.AssignedStaffId == staffId)
                : (s.StaffId == null || s.StaffId == staffId) &&
                  !db.Bookings.Any(b => b.CustomerId == s.CustomerId && BookingSchedule.ReservedStatuses.Contains(b.Status))));

    // Unconfirmed orders that were cancelled/rejected have no assigned employee.
    // Their open tickets go back to general support (if no other ongoing order).
    internal static Task<int> ReleaseUnassignedTicketsAsync(AppDbContext db, Guid bookingId) =>
        db.SupportRequests.Where(s => s.BookingId == bookingId && s.Status != "Closed")
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.BookingId, (Guid?)null).SetProperty(s => s.StaffId, (Guid?)null));

    // Must execute inside the confirmation/assignment transaction.
    internal static async Task SyncTicketsAsync(AppDbContext db, Guid bookingId, Guid customerId, Guid staffId)
    {
        if (await OpenBookings(db, customerId).CountAsync() == 1 &&
            await OpenBookings(db, customerId).AnyAsync(b => b.Id == bookingId))
        {
            await db.SupportRequests.Where(s => s.CustomerId == customerId && s.BookingId == null && s.Status != "Closed")
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.BookingId, (Guid?)bookingId));
        }
        await db.SupportRequests.Where(s => s.BookingId == bookingId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.StaffId, (Guid?)staffId));
    }
}
