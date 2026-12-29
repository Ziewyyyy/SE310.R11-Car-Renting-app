using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

internal static class OperationalRevenue
{
    internal sealed record Entry(DateTime At, decimal Amount);

    internal static async Task<List<Entry>> ReadAsync(
        AppDbContext db,
        DateTime startDate,
        DateTime endDate)
    {
        // Lấy các giao dịch thanh toán thành công.
        var payments = await db.Payments
            .AsNoTracking()
            .Where(p =>
                p.Status == "Success" &&
                p.PaidAt >= startDate &&
                p.PaidAt < endDate)
            .Select(p => new
            {
                At = p.PaidAt!.Value,
                p.Amount
            })
            .ToListAsync();

        // Lấy các đơn đã hoàn tất trả xe.
        var returns = await (
            from r in db.CarHandoverRecords.AsNoTracking()
            join b in db.Bookings.AsNoTracking()
                on r.BookingId equals b.Id
            where r.RecordType == "Return"
                && b.Status == "Completed"
                && (r.SettlementCompletedAt ?? r.RecordedAt) >= startDate
                && (r.SettlementCompletedAt ?? r.RecordedAt) < endDate
            select new
            {
                RecordedAt = r.SettlementCompletedAt ?? r.RecordedAt,
                r.SettlementRefundAmount,
                Deposit = b.DepositAmount ?? 0m,
                r.LateFee,
                r.DamageFee
            })
            .ToListAsync();

        // Trừ phần tiền cọc phải hoàn khi hoàn thành đơn.
        return payments
            .Select(p => new Entry(p.At, p.Amount))
            .Concat(returns.Select(r => new Entry(
                r.RecordedAt,
                -(r.SettlementRefundAmount ?? Math.Max(0m, r.Deposit - r.LateFee - r.DamageFee)))))
            .ToList();
    }
}
