namespace CarRentalFE.Services;

// Scoped to a Blazor circuit. No push transport is used.
// Fetch unread count on entry and every 30 seconds while the circuit is alive.
public sealed class NotificationRefreshService : IAsyncDisposable
{
    private readonly NotificationApiService _api;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private Task? _pollTask;
    private bool _started;
    private bool _hasCount;

    public event Action? Changed;
    public int UnreadCount { get; private set; }

    public NotificationRefreshService(NotificationApiService api) => _api = api;

    public async Task StartAsync()
    {
        lock (_sync)
        {
            if (_started) return;
            _started = true;
        }
        await RefreshAsync();
        _pollTask = PollAsync(_stop.Token);
    }

    public async Task RefreshAsync()
    {
        try
        {
            var next = await _api.GetUnreadCountAsync();
            if (!_hasCount || next != UnreadCount)
            {
                UnreadCount = next;
                _hasCount = true;
                Changed?.Invoke();
            }
        }
        catch (Exception)
        {
            // Keep the last confirmed count on temporary API/auth failures.
            // Next poll retries (for example, after the user logs in).
        }
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await RefreshAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_pollTask is not null)
        {
            try { await _pollTask; }
            catch (OperationCanceledException) { }
        }
        _stop.Dispose();
    }
}
