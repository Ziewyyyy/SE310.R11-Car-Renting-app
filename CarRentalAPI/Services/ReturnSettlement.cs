using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

internal static class ReturnSettlement
{
    internal sealed record Balance(decimal ToCollect, decimal ToRefund);

    // TotalAmount already includes approved extensions. All successful payments,
    // including the original deposit and previously paid extensions, are credited once.
    internal static Balance Calculate(decimal rent, decimal fees, decimal paid)
    {
        var difference = rent + fees - paid;
        return new(Math.Max(0m, difference), Math.Max(0m, -difference));
    }

    internal static async Task<decimal?> LockedTotalAsync(AppDbContext db, Booking booking)
    {
        var fees = await db.CarHandoverRecords
            .Where(r => r.BookingId == booking.Id && r.RecordType == "Return" && r.ReturnCarStatus != null)
            .Select(r => (decimal?)(r.LateFee + r.DamageFee)).SingleOrDefaultAsync();
        return fees.HasValue ? booking.TotalAmount + fees.Value : null;
    }
}
