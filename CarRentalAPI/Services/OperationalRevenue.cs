using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

internal static class OperationalRevenue
{
    internal sealed record Entry(DateTime At, decimal Amount);

    internal static async Task<List<Entry>> ReadAsync(AppDbContext db, DateTime startDate, DateTime endDate)
    {
        var rentals = await (
            from c in db.Contracts.AsNoTracking()
            join b in db.Bookings.AsNoTracking() on c.BookingId equals b.Id
            where (b.Status == "Active" || b.Status == "InProgress" ||
                   b.Status == "ReturnRequested" || b.Status == "Completed")
                && (c.HandedOverAt ?? c.SignedAt) >= startDate
                && (c.HandedOverAt ?? c.SignedAt) < endDate
            select new
            {
                At = c.HandedOverAt ?? c.SignedAt,
                b.TotalAmount,
                Extensions = db.RentalExtensions.Where(e => e.BookingId == b.Id && e.Status == "Approved")
                    .Sum(e => (decimal?)e.ExtraAmount) ?? 0m
            }).ToListAsync();

        var returns = await (
            from r in db.CarHandoverRecords.AsNoTracking()
            join b in db.Bookings.AsNoTracking() on r.BookingId equals b.Id
            where r.RecordType == "Return" && b.Status == "Completed"
                && (r.SettlementCompletedAt ?? b.ActualReturnDate ?? r.RecordedAt) >= startDate
                && (r.SettlementCompletedAt ?? b.ActualReturnDate ?? r.RecordedAt) < endDate
            select new
            {
                At = r.SettlementCompletedAt ?? b.ActualReturnDate ?? r.RecordedAt,
                r.LateFee,
                r.DamageFee,
                Extensions = db.RentalExtensions.Where(e => e.BookingId == b.Id && e.Status == "Approved")
                    .Sum(e => (decimal?)e.ExtraAmount) ?? 0m
            }).ToListAsync();

        return rentals.Select(r => new Entry(r.At, r.TotalAmount - r.Extensions))
            .Concat(returns.Select(r => new Entry(r.At, r.Extensions + r.LateFee + r.DamageFee)))
            .ToList();
    }
}
