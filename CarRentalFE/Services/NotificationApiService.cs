using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace CarRentalFE.Services;

public class NotificationDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Type { get; set; } = "general";
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class NotificationApiService
{
    private readonly HttpClient _http;
    private readonly AuthService _auth;
    public NotificationApiService(HttpClient http, AuthService auth) { _http = http; _auth = auth; }
    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null)
    {
        var session = await _auth.GetSessionAsync();
        using var req = new HttpRequestMessage(method, path);
        if (!string.IsNullOrWhiteSpace(session?.AccessToken)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (body != null) req.Content = JsonContent.Create(body);
        return await _http.SendAsync(req);
    }
    public async Task<List<NotificationDto>> GetMineAsync()
    {
        using var res = await Send(HttpMethod.Get, "notifications");
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<List<NotificationDto>>() ?? new();
    }
    public async Task<int> GetUnreadCountAsync() => (await GetCountsAsync()).Count;

    public async Task<NotificationCounts> GetCountsAsync(DateTime? after = null)
    {
        var path = "notifications/unread-count";
        if (after.HasValue)
            path += "?after=" + Uri.EscapeDataString(after.Value.ToUniversalTime().ToString("O"));
        using var res = await Send(HttpMethod.Get, path);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<NotificationCounts>()
            ?? throw new InvalidOperationException("Không đọc được số thông báo.");
    }

    public sealed record NotificationCounts(int Count, int NewCount, DateTime AsOf);
    public async Task MarkAsync(Guid id, bool read = true)
    {
        using var res = await Send(HttpMethod.Patch, $"notifications/{id}/read?isRead={read.ToString().ToLowerInvariant()}");
        res.EnsureSuccessStatusCode();
    }
    public async Task MarkAllAsync()
    {
        using var res = await Send(HttpMethod.Patch, "notifications/read-all");
        res.EnsureSuccessStatusCode();
    }
    public async Task DeleteAsync(Guid id)
    {
        using var res = await Send(HttpMethod.Delete, $"notifications/{id}");
        res.EnsureSuccessStatusCode();
    }
    public async Task<int> CreateAsync(string title, string content, string type, Guid? userId = null)
    {
        using var res = await Send(HttpMethod.Post, "notifications", new { title, content, type, userId });
        res.EnsureSuccessStatusCode();
        var result = await res.Content.ReadFromJsonAsync<SendResult>();
        return result?.Sent ?? 0;
    }
    private class SendResult { public int Sent { get; set; } }
}
