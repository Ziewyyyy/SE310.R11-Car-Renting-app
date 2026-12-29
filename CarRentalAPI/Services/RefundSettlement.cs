using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// Preserve settlement limits, including unresolved historical refund reservations.
public static class RefundSettlement
{
    private static IQueryable<Refund> BookingRefunds(AppDbContext db, Guid bookingId) =>
        from refund in db.Refunds
        join payment in db.Payments on refund.PaymentId equals payment.Id
        where payment.BookingId == bookingId && payment.Status == "Success" &&
            (refund.Status == "Success" || refund.Status == "QueuedGateway" || refund.Status == "PendingGateway")
        select refund;

    public static async Task<decimal> RemainingSettlementAsync(AppDbContext db, Booking booking)
    {
        var lockedRefund = await db.CarHandoverRecords.Where(r => r.BookingId == booking.Id && r.RecordType == "Return" && r.SettlementCompletedAt != null)
            .Select(r => r.SettlementRefundAmount).SingleOrDefaultAsync();
        if (lockedRefund.HasValue)
        {
            var alreadyReserved = await BookingRefunds(db, booking.Id).SumAsync(r => (decimal?)r.Amount) ?? 0m;
            return Math.Max(0m, lockedRefund.Value - alreadyReserved);
        }
        // Legacy bookings had no separate deposit; do not silently change historical refund rules.
        if (booking.Status != "Completed" || !booking.DepositAmount.HasValue) return decimal.MaxValue;
        var fees = await db.CarHandoverRecords.Where(r => r.BookingId == booking.Id && r.RecordType == "Return")
            .SumAsync(r => (decimal?)(r.LateFee + r.DamageFee)) ?? 0m;
        var reserved = await BookingRefunds(db, booking.Id).SumAsync(r => (decimal?)r.Amount) ?? 0m;
        return Math.Max(0m, booking.DepositAmount.Value - fees - reserved);
    }

}
