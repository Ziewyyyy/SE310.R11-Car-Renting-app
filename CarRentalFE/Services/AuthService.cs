using System.Net.Http.Json;
using CarRentalFE.Models.Auth;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using System.Net.Http.Headers;

namespace CarRentalFE.Services;

public class AuthService
{
    private readonly HttpClient _httpClient;
    private readonly ProtectedLocalStorage _storage;

    public AuthService(HttpClient httpClient, ProtectedLocalStorage storage)
    {
        _httpClient = httpClient;
        _storage = storage;
    }

    public async Task<AuthResult> RegisterAsync(RegisterRequest request)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("auth/register", request);
            return response.IsSuccessStatusCode
                ? new AuthResult(true, "Đăng ký thành công.")
                : new AuthResult(false, await ReadErrorAsync(response));
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    public async Task<AuthResult> LoginAsync(LoginRequest request)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("auth/login", request);
            if (!response.IsSuccessStatusCode)
                return new AuthResult(false, await ReadErrorAsync(response));

            var data = await response.Content.ReadFromJsonAsync<LoginResponse>();
            if (data is null)
                return new AuthResult(false, "Phản hồi từ máy chủ không hợp lệ.");

            await _storage.SetAsync("auth", data);
            return new AuthResult(true, "", data.User.Role);
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    public async Task LogoutAsync()
    {
        await _storage.DeleteAsync("auth");
    }


    public async Task<LoginResponse?> GetSessionAsync()
    {
        try
        {
            var result = await _storage.GetAsync<LoginResponse>("auth");
            return result.Success ? result.Value : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<HttpClient> GetAuthorizedClientAsync()
    {
        var session = await GetSessionAsync();

        if (session == null || string.IsNullOrWhiteSpace(session.AccessToken))
        {
            throw new InvalidOperationException("Bạn chưa đăng nhập hoặc phiên đăng nhập đã hết hạn.");
        }

        _httpClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", session.AccessToken);

        return _httpClient;
    }

    public async Task<Guid?> GetCurrentUserIdAsync()
    {
        var session = await GetSessionAsync();
        // Convert.ToString xử lý được cả Id kiểu Guid lẫn string
        return Guid.TryParse(Convert.ToString(session?.User.Id), out var id) ? id : null;
    }
    private sealed record ErrorBody(string? Message);

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        try
        {
            var body = System.Text.Json.JsonSerializer.Deserialize<ErrorBody>(
                raw, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            if (!string.IsNullOrWhiteSpace(body?.Message))
                return body.Message;
        }
        catch { }

        return $"Lỗi {(int)response.StatusCode}: {raw}";
    }

}