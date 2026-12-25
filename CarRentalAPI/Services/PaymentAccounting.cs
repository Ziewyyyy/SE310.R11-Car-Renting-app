using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

internal static class PaymentAccounting
{
    private const string SuccessfulStatus = "Success";

    internal static decimal PaidAmount(IEnumerable<Payment> payments) =>
        payments.Where(p => p.Status == SuccessfulStatus).Sum(p => p.Amount);

    internal static async Task<decimal> PaidAsync(AppDbContext db, Guid bookingId, CancellationToken token = default) =>
        await db.Payments.Where(p => p.BookingId == bookingId && p.Status == SuccessfulStatus)
            .SumAsync(p => (decimal?)p.Amount, token) ?? 0m;

    internal static Task<bool> HasUnresolvedRefundAsync(AppDbContext db, Guid paymentId) =>
        db.Refunds.AnyAsync(r => r.PaymentId == paymentId && (r.Status == "PendingGateway" || r.Status == "QueuedGateway"));

    internal static async Task<decimal> RefundedAsync(AppDbContext db, Guid paymentId) =>
        await db.Refunds.Where(r => r.PaymentId == paymentId && r.Status == "Success")
            .SumAsync(r => (decimal?)r.Amount) ?? 0m;
}
