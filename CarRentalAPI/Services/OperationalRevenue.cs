using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// Operational revenue: cash receipts until return, then deduct the refundable deposit
// on the return date. Fees retained from the deposit are not counted twice.
internal static class OperationalRevenue
{
    internal sealed record Entry(DateTime At, decimal Amount);
    internal static async Task<List<Entry>> ReadAsync(AppDbContext db, DateTime from, DateTime to)
    {
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Status == "Success" && p.PaidAt >= from && p.PaidAt < to)
            .Select(p => new { At = p.PaidAt!.Value, p.Amount }).ToListAsync();
        var returns = await (from r in db.CarHandoverRecords.AsNoTracking()
            join b in db.Bookings.AsNoTracking() on r.BookingId equals b.Id
            where r.RecordType == "Return" && b.Status == "Completed"
                && r.RecordedAt >= from && r.RecordedAt < to
            select new { r.RecordedAt, Deposit = b.DepositAmount ?? 0m, r.LateFee, r.DamageFee })
            .ToListAsync();
        return payments.Select(p => new Entry(p.At, p.Amount))
            .Concat(returns.Select(r => new Entry(r.RecordedAt,
                -Math.Max(0m, r.Deposit - r.LateFee - r.DamageFee)))).ToList();
    }
}
