using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CarRentalFE.Services;

// Scope: Blazor circuit, with a browser/user-specific seen watermark across navigation.
public sealed class NotificationRefreshService : IAsyncDisposable
{
    private readonly NotificationApiService _api;
    private readonly AuthService _auth;
    private readonly ProtectedLocalStorage _storage;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private Task? _pollTask;
    private bool _started;
    private bool _hasCount;
    private Guid? _userId;
    private DateTime? _seenThrough;

    public event Action? Changed;
    public int UnreadCount { get; private set; }
    public int NewCount { get; private set; }

    public NotificationRefreshService(NotificationApiService api, AuthService auth, ProtectedLocalStorage storage)
    {
        _api = api;
        _auth = auth;
        _storage = storage;
    }

    public async Task StartAsync()
    {
        lock (_sync)
        {
            if (_started) return;
            _started = true;
        }
        await RefreshAsync();
        if (!_stop.IsCancellationRequested) _pollTask = PollAsync(_stop.Token);
    }

    private string StorageKey => $"rento-notifications-seen-v1:{_userId}";

    private async Task<bool> LoadIdentityAsync()
    {
        var userId = await _auth.GetCurrentUserIdAsync();
        if (userId != _userId)
        {
            _userId = userId;
            _seenThrough = null;
            _hasCount = false;
            UnreadCount = NewCount = 0;
            Changed?.Invoke();
        }
        if (userId is null) return false;
        try
        {
            var stored = await _storage.GetAsync<DateTime>(StorageKey);
            if (stored.Success && stored.Value != default &&
                (!_seenThrough.HasValue || stored.Value > _seenThrough.Value))
                _seenThrough = stored.Value.ToUniversalTime();
        }
        catch (Exception) { /* Browser storage may be temporarily unavailable. */ }
        return true;
    }

    private async Task SaveSeenAsync(DateTime timestamp)
    {
        timestamp = timestamp.ToUniversalTime();
        if (_seenThrough.HasValue && timestamp <= _seenThrough.Value) return;
        _seenThrough = timestamp;
        try { await _storage.SetAsync(StorageKey, timestamp); }
        catch (Exception) { /* Keep the watermark for this circuit. */ }
    }

    private void UpdateCounts(int unread, int fresh)
    {
        if (!_hasCount || unread != UnreadCount || fresh != NewCount)
        {
            UnreadCount = unread;
            NewCount = fresh;
            _hasCount = true;
            Changed?.Invoke();
        }
    }

    private async Task RefreshCoreAsync()
    {
        var counts = await _api.GetCountsAsync(_seenThrough);
        if (!_seenThrough.HasValue)
        {
            // First use after this update: keep history and unread state, but don't
            // present every historical notification as newly arrived.
            await SaveSeenAsync(counts.AsOf);
            UpdateCounts(counts.Count, 0);
        }
        else
        {
            UpdateCounts(counts.Count, counts.NewCount);
        }
    }

    public async Task RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (await LoadIdentityAsync()) await RefreshCoreAsync();
        }
        catch (Exception) { /* Keep last confirmed count on temporary errors. */ }
        finally { _gate.Release(); }
    }

    // Only acknowledge the latest notification actually displayed, not ones which
    // arrive while the list request is in flight. IsRead remains independent.
    public async Task MarkSeenAsync(IEnumerable<NotificationDto> displayed)
    {
        var latest = displayed.Select(n => (DateTime?)n.CreatedAt).Max();
        if (!latest.HasValue) return;
        await _gate.WaitAsync();
        try
        {
            if (!await LoadIdentityAsync()) return;
            if (_seenThrough.HasValue && latest.Value <= _seenThrough.Value) return;
            await SaveSeenAsync(latest.Value);
            await RefreshCoreAsync();
        }
        catch (Exception) { /* Retry on the next poll or successful list load. */ }
        finally { _gate.Release(); }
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
