using System.Data;
using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

/// <summary>Releases unpaid, unassigned pending orders after their confirmation deadline.</summary>
public sealed class PendingBookingExpiryWorker(
    IServiceScopeFactory scopeFactory,
    PendingBookingExpiry expiry,
    ILogger<PendingBookingExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Run immediately at startup and every minute thereafter.
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ExpireBatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Failed to expire pending bookings; will retry."); }

            try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task ExpireBatchAsync(CancellationToken token)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<NotificationPublisher>();
        var cutoff = expiry.Cutoff(DateTime.UtcNow);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        // Never silently cancel legacy/anomalous orders with payment records.
        var eligible = db.Bookings.Where(b => b.Status == "Pending" && b.AssignedStaffId == null &&
            b.CreatedAt <= cutoff && !db.Payments.Any(p => p.BookingId == b.Id));

        var candidates = await eligible.AsNoTracking().OrderBy(b => b.CreatedAt).ThenBy(b => b.Id)
            .Select(b => new { b.Id, b.CustomerId }).Take(100).ToListAsync(token);

        var expired = 0;
        foreach (var booking in candidates)
        {
            // Only the successful conditional updater may publish an expiry notification.
            var changed = await eligible.Where(b => b.Id == booking.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(b => b.Status, "Cancelled"), token);
            if (changed == 0) continue;

            await BookingAccess.ReleaseUnassignedTicketsAsync(db, booking.Id);
            publisher.Add(booking.CustomerId, "booking", "Đơn thuê đã hết hạn",
                $"Đơn thuê {booking.Id} đã tự động hủy vì quá thời hạn chờ xác nhận. Bạn có thể đặt lại xe nếu lịch còn trống.");
            expired++;
        }

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        if (expired > 0) logger.LogInformation("Expired {Count} pending bookings.", expired);
    }
}
