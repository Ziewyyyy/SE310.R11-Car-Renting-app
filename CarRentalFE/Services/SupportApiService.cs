using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace CarRentalFE.Services;

public record SupportTicketItem(
    Guid Id, string Code, string Title, string Category, string Priority, string Status,
    DateTime CreatedAt, Guid? StaffId, string? StaffName,
    Guid CustomerId, string CustomerName, string CustomerEmail, Guid? BookingId = null);

public record SupportReplyItem(
    Guid Id, Guid StaffId, string StaffName, string Content, bool IsInternal, bool IsFromCustomer, DateTime CreatedAt);

public record SupportBookingInfo(
    Guid Id, string Code, string CarName, DateTime PickupDate, DateTime ReturnDate, string Status);

public record SupportTicketDetail(
    Guid Id, string Code, string Title, string Category, string Content, string Priority, string Status,
    DateTime CreatedAt, Guid? StaffId, string? StaffName,
    Guid CustomerId, string CustomerName, string CustomerEmail, string CustomerPhone,
    SupportBookingInfo? LatestBooking,
    int TotalOrders, int PreviousTickets, List<SupportReplyItem> Replies, bool HasAttachment = false, Guid? BookingId = null);

public record AssigneeItem(Guid Id, string FullName);

public record ApiResult<T>(bool Ok, T? Data, string? Error, HttpStatusCode Status);

public class SupportApiService
{
    private readonly HttpClient _http;
    private readonly AuthService _auth;

    public SupportApiService(HttpClient http, AuthService auth)
    {
        _http = http;
        _auth = auth;
    }

    public Task<ApiResult<List<SupportTicketItem>>> GetTicketsAsync() =>
        SendAsync<List<SupportTicketItem>>(HttpMethod.Get, "support-requests");

    public Task<ApiResult<SupportTicketDetail>> GetDetailAsync(Guid id) =>
        SendAsync<SupportTicketDetail>(HttpMethod.Get, $"support-requests/{id}");

    public Task<ApiResult<List<AssigneeItem>>> GetAssigneesAsync() =>
        SendAsync<List<AssigneeItem>>(HttpMethod.Get, "support-requests/assignees");

    public Task<ApiResult<object>> UpdateStatusAsync(Guid id, string status) =>
        SendAsync<object>(HttpMethod.Patch, $"support-requests/{id}/status", new { status, staffId = (Guid?)null });

    public Task<ApiResult<object>> AssignAsync(Guid id, Guid? staffId) =>
        SendAsync<object>(HttpMethod.Patch, $"support-requests/{id}/assign", new { staffId });

    public Task<ApiResult<object>> ReplyAsync(Guid id, string content, bool isInternal) =>
        SendAsync<object>(HttpMethod.Post, $"support-requests/{id}/replies", new { content, isInternal });

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string url, object? body = null)
    {
        // GetSessionAsync tự bắt lỗi và trả null nếu chưa đăng nhập (API sẽ trả 401)
        var session = await _auth.GetSessionAsync();
        var token = session?.AccessToken;

        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        try
        {
            using var response = await _http.SendAsync(request);

            if (response.IsSuccessStatusCode)
            {
                T? data = default;
                if (response.StatusCode != HttpStatusCode.NoContent &&
                    response.Content.Headers.ContentLength != 0)
                {
                    data = await response.Content.ReadFromJsonAsync<T>();
                }
                return new ApiResult<T>(true, data, null, response.StatusCode);
            }

            return new ApiResult<T>(false, default, await ReadErrorAsync(response), response.StatusCode);
        }
        catch (HttpRequestException)
        {
            return new ApiResult<T>(false, default, "Không kết nối được máy chủ.", HttpStatusCode.ServiceUnavailable);
        }
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.";
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return "Bạn không có quyền truy cập trang này.";

        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString() ?? "Đã có lỗi xảy ra.";
        }
        catch
        {
            // body không phải JSON
        }
        return "Đã có lỗi xảy ra.";
    }
}
