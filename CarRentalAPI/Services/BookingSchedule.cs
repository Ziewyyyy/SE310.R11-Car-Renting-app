using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

public static class BookingSchedule
{
    internal static readonly string[] ReservedStatuses =
        ["Pending", "Confirmed", "Active", "InProgress", "ReturnRequested"];

    internal static readonly string[] ConfirmedStatuses =
        ["Confirmed", "Active", "InProgress", "ReturnRequested"];

    internal static readonly string[] ActiveRentalStatuses =
        ["Active", "InProgress", "ReturnRequested"];

    internal static IQueryable<Booking> OverlappingBookings(AppDbContext db, DateTime from, DateTime to,
        bool includePending = true)
    {
        var statuses = includePending ? ReservedStatuses : ConfirmedStatuses;
        return db.Bookings.Where(b => statuses.Contains(b.Status) && b.PickupDate < to && b.ReturnDate > from);
    }

    internal static IQueryable<TestDriveBooking> OverlappingTestDrives(AppDbContext db, DateTime from, DateTime to)
    {
        var earliestStart = from.AddHours(-1);
        return db.TestDriveBookings.Where(d => d.Status == "Confirmed" &&
            d.ScheduledAt < to && d.ScheduledAt > earliestStart);
    }

    internal static Task<bool> HasTestDriveAsync(AppDbContext db, Guid carId, DateTime from, DateTime to) =>
        OverlappingTestDrives(db, from, to).AnyAsync(d => d.CarId == carId);
}
