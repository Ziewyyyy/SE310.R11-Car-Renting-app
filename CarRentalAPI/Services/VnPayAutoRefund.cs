using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// Reserve deposit refunds in the return transaction; the worker sends each reservation at most once.
public static class VnPayAutoRefund
{
    private static IQueryable<Refund> BookingRefunds(AppDbContext db, Guid bookingId) =>
        from refund in db.Refunds
        join payment in db.Payments on refund.PaymentId equals payment.Id
        where payment.BookingId == bookingId && payment.Status == "Success" &&
            (refund.Status == "Success" || refund.Status == "QueuedGateway" || refund.Status == "PendingGateway")
        select refund;

    public static async Task<decimal> RemainingSettlementAsync(AppDbContext db, Booking booking)
    {
        // Legacy bookings had no separate deposit; do not silently change historical refund rules.
        if (booking.Status != "Completed" || !booking.DepositAmount.HasValue) return decimal.MaxValue;
        var fees = await db.CarHandoverRecords.Where(r => r.BookingId == booking.Id && r.RecordType == "Return")
            .SumAsync(r => (decimal?)(r.LateFee + r.DamageFee)) ?? 0m;
        var reserved = await BookingRefunds(db, booking.Id).SumAsync(r => (decimal?)r.Amount) ?? 0m;
        return Math.Max(0m, booking.DepositAmount.Value - fees - reserved);
    }

    public static async Task<decimal> QueueAsync(AppDbContext db, Booking booking, decimal refundable)
    {
        var reserved = await BookingRefunds(db, booking.Id).SumAsync(r => (decimal?)r.Amount) ?? 0m;
        var remaining = Math.Max(0m, refundable - reserved);
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.BookingId == booking.Id && p.Status == "Success" && p.Method == "VNPay" &&
                p.VnPayCreatedDate != null && p.TransactionCode != null && p.VnPayTransactionNo != null)
            .OrderBy(p => p.PaidAt).ThenBy(p => p.Id).ToListAsync();
        decimal queued = 0;
        foreach (var payment in payments)
        {
            if (remaining <= 0) break;
            var prior = await db.Refunds.Where(r => r.PaymentId == payment.Id &&
                (r.Status == "Success" || r.Status == "PendingGateway" || r.Status == "QueuedGateway"))
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;
            // If another refund is unresolved, leave the remaining deposit for manual review.
            if (await db.Refunds.AnyAsync(r => r.PaymentId == payment.Id &&
                (r.Status == "PendingGateway" || r.Status == "QueuedGateway"))) continue;
            var amount = Math.Floor(Math.Min(remaining, Math.Max(0m, payment.Amount - prior)));
            if (amount <= 0) continue;
            db.Refunds.Add(new Refund
            {
                PaymentId = payment.Id, Amount = amount, Status = "QueuedGateway",
                Reference = Guid.NewGuid().ToString("N").ToUpperInvariant(),
                Reason = "Hoàn cọc tự động sau khi trả xe"
            });
            remaining -= amount;
            queued += amount;
        }
        return queued;
    }
}

public sealed class VnPayAutoRefundWorker(IServiceScopeFactory scopes, ILogger<VnPayAutoRefundWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessOneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "VNPay automatic refund worker could not process a reservation.");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessOneAsync(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var gateway = scope.ServiceProvider.GetRequiredService<VnPayRefundGateway>();
        if (!gateway.IsConfigured) return; // Keep queued until configured; no request was sent.
        var work = await (from refund in db.Refunds.AsNoTracking()
                          join payment in db.Payments.AsNoTracking() on refund.PaymentId equals payment.Id
                          join booking in db.Bookings.AsNoTracking() on payment.BookingId equals booking.Id
                          join handover in db.CarHandoverRecords.AsNoTracking() on booking.Id equals handover.BookingId
                          where refund.Status == "QueuedGateway" && booking.Status == "Completed" &&
                              payment.Status == "Success" && payment.Method == "VNPay" && handover.RecordType == "Return" &&
                              handover.StaffId != null
                          orderby refund.CreatedAt
                          select new { Refund = refund, Payment = payment, Booking = booking, Actor = handover.StaffId!.Value })
            .FirstOrDefaultAsync(token);
        if (work is null) return;

        // Atomic durable claim. Once claimed, never resend automatically after timeout/crash.
        var claimed = await db.Refunds.Where(r => r.Id == work.Refund.Id && r.Status == "QueuedGateway")
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "PendingGateway")
                .SetProperty(r => r.CreatedAt, DateTime.UtcNow), token);
        if (claimed != 1) return;
        if (!await gateway.SendAsync(work.Payment, work.Refund, work.Actor))
        {
            logger.LogWarning("Refund {RefundId} requires VNPay reconciliation; no automatic retry.", work.Refund.Id);
            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var changed = await db.Refunds.Where(r => r.Id == work.Refund.Id && r.Status == "PendingGateway")
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "Success")
                .SetProperty(r => r.ResolutionEvidence, "Phản hồi VNPay đã xác minh tự động"), token);
        if (changed == 1)
        {
            db.AuditLogs.Add(new AuditLog { ActorId = work.Actor, Action = "AutoVnPayRefund", EntityName = nameof(Refund), EntityId = work.Refund.Id.ToString() });
            var publisher = scope.ServiceProvider.GetRequiredService<NotificationPublisher>();
            publisher.Add(work.Booking.CustomerId, "payment", "Đã hoàn tiền qua VNPay",
                $"Đã xác nhận hoàn {work.Refund.Amount:N0} VND cho đơn {work.Booking.Id}.");
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
    }
}
