using CarRentalAPI.Data;
using CarRentalAPI.Services;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

/// <summary>
/// Sends customer reminders one day before and on the scheduled return date.
/// Booking.ReturnDate is stored in UTC; calendar-day checks use Vietnam time (UTC+7).
/// </summary>
public sealed class CarReturnReminderWorker : BackgroundService
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CarReturnReminderWorker> _logger;

    public CarReturnReminderWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<CarReturnReminderWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Check immediately on startup, then every five minutes.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendDueRemindersAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to process car return reminders.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SendDueRemindersAsync(CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var vietnamToday = nowUtc.Add(VietnamOffset).Date;
        var vietnamTomorrow = vietnamToday.AddDays(1);

        var todayStartUtc = DateTime.SpecifyKind(vietnamToday, DateTimeKind.Utc)
            .Subtract(VietnamOffset);
        var dayAfterTomorrowStartUtc = todayStartUtc.AddDays(2);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<NotificationPublisher>();

        var bookings = await db.Bookings
            .AsNoTracking()
            .Where(b =>
                (b.Status == "Active" ||
                 b.Status == "InProgress" ||
                 b.Status == "ReturnRequested") &&
                b.ReturnDate >= todayStartUtc &&
                b.ReturnDate < dayAfterTomorrowStartUtc)
            .Select(b => new { b.Id, b.CustomerId, b.ReturnDate })
            .ToListAsync(cancellationToken);

        foreach (var booking in bookings)
        {
            var localReturnDate = booking.ReturnDate.Add(VietnamOffset).Date;
            string marker;
            string title;
            string message;

            if (localReturnDate == vietnamTomorrow)
            {
                marker = $"[CarReturnReminder:Tomorrow:{booking.Id}]";
                title = "Sắp đến hạn trả xe";
                message = $"Đơn thuê của bạn sẽ đến hạn trả xe vào ngày mai ({vietnamTomorrow:dd/MM/yyyy}). Vui lòng chuẩn bị phương tiện để bàn giao cho nhân viên.";
            }
            else if (localReturnDate == vietnamToday)
            {
                marker = $"[CarReturnReminder:DueToday:{booking.Id}]";
                title = "Hôm nay là hạn trả xe";
                message = $"Hôm nay ({vietnamToday:dd/MM/yyyy}) là ngày trả xe theo hợp đồng. Vui lòng thực hiện trả xe đúng thời gian đã đăng ký.";
            }
            else
            {
                continue;
            }

            var alreadySent = await db.Notifications
                .AsNoTracking()
                .AnyAsync(n =>
                    n.UserId == booking.CustomerId &&
                    n.Type == "booking" &&
                    n.Content.Contains(marker),
                    cancellationToken);

            if (alreadySent)
                continue;

            publisher.Add(
                booking.CustomerId,
                "booking",
                title,
                $"{message}\n{marker}");
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
