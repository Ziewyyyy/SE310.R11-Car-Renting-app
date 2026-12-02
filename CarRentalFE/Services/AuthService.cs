using System.Net;
using System.Net.Http.Json;
using CarRentalFE.Models.Auth;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using System.Net.Http.Headers;
namespace CarRentalFE.Services;

public class AuthService
{
    private readonly HttpClient _httpClient;
    private readonly ProtectedLocalStorage _storage;

    // Báo cho layout (header) biết hồ sơ vừa đổi để cập nhật tên/avatar
    public static event Action? SessionChanged;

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
                ? new AuthResult(true, await ReadMessageAsync(response, "Đăng ký thành công."))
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
            return await HandleLoginResponseAsync(response);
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

    public async Task<AuthResult> GoogleLoginAsync(string idToken)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("auth/google", new { idToken });
            return await HandleLoginResponseAsync(response);
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    public async Task<AuthResult> ConfirmEmailAsync(string email, string token)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("auth/confirm-email", new { email, token });
            return response.IsSuccessStatusCode
                ? new AuthResult(true, await ReadMessageAsync(response, "Xác nhận email thành công."))
                : new AuthResult(false, await ReadErrorAsync(response));
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    public async Task<AuthResult> ResendConfirmationAsync(string email)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("auth/resend-confirmation", new { email });
            return response.IsSuccessStatusCode
                ? new AuthResult(true, await ReadMessageAsync(response, "Đã gửi lại email xác nhận."))
                : new AuthResult(false, await ReadErrorAsync(response));
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    private async Task<AuthResult> HandleLoginResponseAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            return new AuthResult(
                false,
                await ReadErrorAsync(response),
                NeedsConfirmation: response.StatusCode == HttpStatusCode.Forbidden);
        }

        var data = await response.Content.ReadFromJsonAsync<LoginResponse>();
        if (data is null)
            return new AuthResult(false, "Phản hồi từ máy chủ không hợp lệ.");

        await _storage.SetAsync("auth", data);
        return new AuthResult(true, "", data.User.Role);
    }

    private static async Task<string> ReadMessageAsync(HttpResponseMessage response, string fallback)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ErrorBody>(
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            if (!string.IsNullOrWhiteSpace(body?.Message))
                return body.Message;
        }
        catch { }

        return fallback;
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
    // GET users/me: hồ sơ mới nhất từ server
    public async Task<ProfileResponse?> GetProfileAsync()
    {
        try
        {
            var client = await GetAuthorizedClientAsync();
            return await client.GetFromJsonAsync<ProfileResponse>("users/me");
        }
        catch
        {
            return null;
        }
    }

    // PUT users/me: cập nhật hồ sơ, rồi đồng bộ lại phiên đã lưu để header/sidebar đổi theo
    public async Task<AuthResult> UpdateProfileAsync(UpdateProfileRequest request)
    {
        try
        {
            var client = await GetAuthorizedClientAsync();
            var response = await client.PutAsJsonAsync("users/me", request);

            if (!response.IsSuccessStatusCode)
                return new AuthResult(false, await ReadErrorAsync(response));

            var session = await GetSessionAsync();
            if (session is not null)
            {
                session.User.FullName = request.FullName;
                session.User.Email = request.Email;
                session.User.Phone = request.Phone;
                await _storage.SetAsync("auth", session);
                SessionChanged?.Invoke();
            }

            return new AuthResult(true, await ReadMessageAsync(response, "Đã lưu thay đổi."));
        }
        catch (InvalidOperationException ex)
        {
            return new AuthResult(false, ex.Message);
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    // PATCH users/me/password
    public async Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request)
    {
        try
        {
            var client = await GetAuthorizedClientAsync();
            using var message = new HttpRequestMessage(HttpMethod.Patch, "users/me/password")
            {
                Content = JsonContent.Create(request)
            };
            var response = await client.SendAsync(message);

            return response.IsSuccessStatusCode
                ? new AuthResult(true, await ReadMessageAsync(response, "Đổi mật khẩu thành công."))
                : new AuthResult(false, await ReadErrorAsync(response));
        }
        catch (InvalidOperationException ex)
        {
            return new AuthResult(false, ex.Message);
        }
        catch (HttpRequestException)
        {
            return new AuthResult(false, "Không kết nối được máy chủ.");
        }
    }

    // Trả về toàn bộ thông tin người dùng đã lưu lúc đăng nhập (Id, FullName, Email, Phone, Role)
    public async Task<UserInfo?> GetCurrentUserAsync()
    {
        var session = await GetSessionAsync();
        return session?.User;
    }

    public async Task<string?> GetCurrentUserNameAsync()
    {
        var session = await GetSessionAsync();
        return session?.User.FullName;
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