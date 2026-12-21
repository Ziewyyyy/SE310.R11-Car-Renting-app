using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CarRentalAPI.Services;

public static class BookingSchedule
{
    internal static readonly string[] ReservedStatuses =
        ["Pending", "Confirmed", "Active", "InProgress", "ReturnRequested"];

    internal static Task<bool> HasTestDriveAsync(AppDbContext db, Guid carId, DateTime from, DateTime to)
    {
        var earliestStart = from.AddHours(-1);
        return db.TestDriveBookings.AnyAsync(d => d.CarId == carId && d.Status == "Confirmed" &&
            d.ScheduledAt < to && d.ScheduledAt > earliestStart);
    }

    internal static bool IsSerializationFailure(Exception ex) =>
        ex is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure } ||
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure };
}
