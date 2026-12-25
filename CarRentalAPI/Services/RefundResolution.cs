using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// Both manual and automatic gateway paths finalize a durable reservation at most once.
internal static class RefundResolution
{
    internal static async Task<bool> ResolveAsync(AppDbContext db, NotificationPublisher publisher,
        Guid refundId, Booking booking, Guid actor, bool paid, string evidence, string auditAction,
        string successMessage, CancellationToken token = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var changed = await db.Refunds.Where(r => r.Id == refundId && r.Status == "PendingGateway")
            .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.Status, paid ? "Success" : "Failed")
                .SetProperty(r => r.ResolutionEvidence, evidence), token);
        if (changed == 0) return false;

        db.AuditLogs.Add(new AuditLog
        {
            ActorId = actor, EntityName = nameof(Refund), EntityId = refundId.ToString(), Action = auditAction
        });
        if (paid)
        {
            // Verified refunds are only permitted on fully refunded duplicate/cancelled payments.
            var paymentId = await db.Refunds.Where(r => r.Id == refundId).Select(r => r.PaymentId).SingleAsync(token);
            await db.Payments.Where(p => p.Id == paymentId && p.Status == "Verified")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "Refunded"), token);
            publisher.Add(booking.CustomerId, "payment", "Đã hoàn tiền qua VNPay", successMessage);
        }

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }
}
