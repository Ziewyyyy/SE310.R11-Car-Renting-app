using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CarRentalAPI.Dtos.Auth;
using CarRentalAPI.Models;
using CarRentalAPI.Repositories;
using CarRentalAPI.Services.Results;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace CarRentalAPI.Services;

public sealed class AuthService : IAuthService
{
    private readonly IAuthRepository _repository;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly JwtTokenService _tokenService;
    private readonly IJwtBlacklistService _jwtBlacklist;
    private readonly IEmailSender _emailSender;
    private readonly IConfiguration _config;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IAuthRepository repository,
        IPasswordHasher<User> passwordHasher,
        JwtTokenService tokenService,
        IJwtBlacklistService jwtBlacklist,
        IEmailSender emailSender,
        IConfiguration config,
        ILogger<AuthService> logger)
    {
        _repository = repository;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _jwtBlacklist = jwtBlacklist;
        _emailSender = emailSender;
        _config = config;
        _logger = logger;
    }

    public async Task<AuthResult> RegisterAsync(RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) ||
            string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "FullName, Email and Password are required.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (!IsValidEmail(email))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Email format is invalid.");
        }

        if (request.Password.Length < 8)
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Password must be at least 8 characters.");
        }

        if (await _repository.EmailExistsAsync(email))
        {
            return new AuthResult((int)HttpStatusCode.Conflict,
                "Email is already registered. If you haven't confirmed it, request a new confirmation email.");
        }

        DateTime? birthDate = null;
        if (!string.IsNullOrWhiteSpace(request.BirthDate))
        {
            if (!DateTime.TryParseExact(request.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed) || parsed.Date > DateTime.Today || parsed.Year < 1900)
                return new AuthResult((int)HttpStatusCode.BadRequest, "Ngày sinh không hợp lệ.");
            birthDate = parsed.Date;
        }
        var address = request.Address?.Trim();
        if (address?.Length > 255)
            return new AuthResult((int)HttpStatusCode.BadRequest, "Địa chỉ tối đa 255 ký tự.");

        var user = new User
        {
            FullName = request.FullName.Trim(),
            Email = email,
            Phone = request.Phone?.Trim() ?? "",
            Address = string.IsNullOrEmpty(address) ? null : address,
            DateOfBirth = birthDate,
            Role = "Customer",
            EmailConfirmed = false
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);
        var token = SetConfirmationToken(user);

        await _repository.AddUserAsync(user);
        await _repository.SaveChangesAsync();

        return await SendConfirmationEmailAsync(user, token,
            "Đăng ký thành công. Vui lòng kiểm tra email để xác nhận tài khoản.");
    }

    public async Task<AuthResult> ConfirmEmailAsync(ConfirmEmailRequest request)
    {
        const string invalid = "Liên kết xác nhận không hợp lệ hoặc đã hết hạn.";

        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, invalid);
        }

        var user = await _repository.FindUserByEmailAsync(request.Email.Trim().ToLowerInvariant());
        if (user is null)
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, invalid);
        }

        if (user.EmailConfirmed)
        {
            return new AuthResult((int)HttpStatusCode.OK, "Email đã được xác nhận trước đó.");
        }

        if (user.EmailConfirmationTokenHash is null ||
            user.EmailConfirmationExpiresAt is null ||
            user.EmailConfirmationExpiresAt <= DateTime.UtcNow ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(user.EmailConfirmationTokenHash),
                Encoding.UTF8.GetBytes(HashToken(request.Token))))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, invalid);
        }

        user.EmailConfirmed = true;
        user.EmailConfirmationTokenHash = null;
        user.EmailConfirmationExpiresAt = null;
        await _repository.SaveChangesAsync();

        return new AuthResult((int)HttpStatusCode.OK, "Xác nhận email thành công. Bạn có thể đăng nhập.");
    }

    public async Task<AuthResult> ResendConfirmationAsync(ResendConfirmationRequest request)
    {
        const string generic = "Nếu email tồn tại và chưa xác nhận, chúng tôi đã gửi lại email xác nhận.";

        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Email is required.");
        }

        var user = await _repository.FindUserByEmailAsync(request.Email.Trim().ToLowerInvariant());
        if (user is null || user.EmailConfirmed || string.IsNullOrEmpty(user.PasswordHash))
        {
            return new AuthResult((int)HttpStatusCode.OK, generic);
        }

        var token = SetConfirmationToken(user);
        await _repository.SaveChangesAsync();

        var sent = await SendConfirmationEmailAsync(user, token, generic);
        return sent;
    }

    public async Task<AuthResult> LoginAsync(LoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Email and Password are required.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (!IsValidEmail(email))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Email format is invalid.");
        }

        var user = await _repository.FindUserByEmailAsync(email);
        if (user is null ||
            user.IsDisabled ||
            string.IsNullOrEmpty(user.PasswordHash) ||
            _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) ==
            PasswordVerificationResult.Failed)
        {
            return new AuthResult((int)HttpStatusCode.Unauthorized, "Invalid email or password.");
        }

        if (!user.EmailConfirmed)
        {
            return new AuthResult((int)HttpStatusCode.Forbidden,
                "Email chưa được xác nhận. Vui lòng kiểm tra hộp thư của bạn.");
        }

        return new AuthResult((int)HttpStatusCode.OK, Response: await CreateAuthResponseAsync(user));
    }

    public async Task<AuthResult> GoogleLoginAsync(GoogleLoginRequest request)
    {
        var clientId = _config["Google:ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return new AuthResult((int)HttpStatusCode.ServiceUnavailable, "Google login is not configured.");
        }

        if (string.IsNullOrWhiteSpace(request.IdToken))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "IdToken is required.");
        }

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await GoogleJsonWebSignature.ValidateAsync(
                request.IdToken,
                new GoogleJsonWebSignature.ValidationSettings { Audience = new[] { clientId } });
        }
        catch (InvalidJwtException ex)
        {
            _logger.LogWarning(ex, "Google token validation failed");
            return new AuthResult((int)HttpStatusCode.Unauthorized,
                "Google token không hợp lệ: " + ex.Message);
        }

        if (!payload.EmailVerified || string.IsNullOrWhiteSpace(payload.Email))
        {
            return new AuthResult((int)HttpStatusCode.Unauthorized, "Email Google chưa được xác minh.");
        }

        var email = payload.Email.Trim().ToLowerInvariant();
        var user = await _repository.FindUserByEmailAsync(email);

        if (user?.IsDisabled == true)
            return new AuthResult((int)HttpStatusCode.Unauthorized, "Tài khoản không khả dụng.");

        if (user is null)
        {
            user = new User
            {
                FullName = string.IsNullOrWhiteSpace(payload.Name) ? email : payload.Name.Trim(),
                Email = email,
                Phone = "",
                Role = "Customer",
                PasswordHash = "",
                EmailConfirmed = true,
                GoogleSubject = payload.Subject
            };
            await _repository.AddUserAsync(user);
        }
        else
        {
            if (user.GoogleSubject is null)
            {
                user.GoogleSubject = payload.Subject;
            }
            else if (user.GoogleSubject != payload.Subject)
            {
                return new AuthResult((int)HttpStatusCode.Unauthorized, "Tài khoản Google không khớp.");
            }

            user.EmailConfirmed = true;
            user.EmailConfirmationTokenHash = null;
            user.EmailConfirmationExpiresAt = null;
        }

        await _repository.SaveChangesAsync();
        return new AuthResult((int)HttpStatusCode.OK, Response: await CreateAuthResponseAsync(user));
    }

    public async Task<AuthResult> RefreshAsync(RefreshRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "RefreshToken is required.");
        }

        var tokenHash = _tokenService.HashRefreshToken(request.RefreshToken);
        var storedToken = await _repository.FindRefreshTokenAsync(tokenHash);
        if (storedToken is null ||
            storedToken.RevokedAt.HasValue ||
            storedToken.ExpiresAt <= DateTime.UtcNow)
        {
            return new AuthResult((int)HttpStatusCode.Unauthorized, "Invalid or expired refresh token.");
        }

        var user = await _repository.FindUserByIdAsync(storedToken.UserId);
        if (user is null || user.IsDisabled || storedToken.SessionVersion != user.SessionVersion)
        {
            return new AuthResult((int)HttpStatusCode.Unauthorized, "Phiên đăng nhập không còn hiệu lực.");
        }

        storedToken.RevokedAt = DateTime.UtcNow;
        return new AuthResult((int)HttpStatusCode.OK, Response: await CreateAuthResponseAsync(user));
    }

    public async Task<AuthResult> LogoutAsync(
        Guid userId,
        LogoutRequest request,
        string? accessTokenJti,
        DateTime? accessTokenExpiresAt)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "RefreshToken is required.");
        }

        var tokenHash = _tokenService.HashRefreshToken(request.RefreshToken);
        var revoked = await _repository.RevokeRefreshTokenAsync(tokenHash, userId);
        if (!revoked)
        {
            return new AuthResult((int)HttpStatusCode.BadRequest, "Refresh token is invalid.");
        }

        if (!string.IsNullOrWhiteSpace(accessTokenJti))
        {
            _jwtBlacklist.Add(accessTokenJti, accessTokenExpiresAt ?? DateTime.UtcNow);
        }

        return new AuthResult((int)HttpStatusCode.OK, "Logged out successfully.");
    }

    // ---------- helpers ----------

    private static string SetConfirmationToken(User user)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        user.EmailConfirmationTokenHash = HashToken(token);
        user.EmailConfirmationExpiresAt = DateTime.UtcNow.AddHours(24);
        return token;
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private async Task<AuthResult> SendConfirmationEmailAsync(User user, string token, string successMessage)
    {
        var baseUrl = (_config["Frontend:BaseUrl"] ?? "").TrimEnd('/');
        var link = $"{baseUrl}/confirm-email?email={Uri.EscapeDataString(user.Email)}&token={Uri.EscapeDataString(token)}";
        var safeLink = WebUtility.HtmlEncode(link);
        var name = WebUtility.HtmlEncode(user.FullName);

        var html = $"""
            <div style="font-family:Arial,sans-serif;max-width:480px;margin:auto;color:#222">
              <h2>Xin chào {name},</h2>
              <p>Cảm ơn bạn đã đăng ký RENTO. Nhấn nút bên dưới để xác nhận email (có hiệu lực 24 giờ):</p>
              <p>
                <a href="{safeLink}"
                   style="display:inline-block;padding:12px 24px;background:#2563eb;color:#fff;text-decoration:none;border-radius:8px">
                  Xác nhận email
                </a>
              </p>
              <p style="font-size:13px;color:#666">Nếu nút không hoạt động, hãy mở liên kết sau:<br>{safeLink}</p>
              <p style="font-size:13px;color:#666">Nếu bạn không đăng ký tài khoản này, hãy bỏ qua email.</p>
            </div>
            """;

        try
        {
            await _emailSender.SendAsync(user.Email, "Xác nhận tài khoản RENTO", html);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send confirmation email to {Email}", user.Email);
            return new AuthResult((int)HttpStatusCode.InternalServerError,
                "Tài khoản đã được tạo nhưng không gửi được email xác nhận. Vui lòng thử gửi lại.");
        }

        return new AuthResult((int)HttpStatusCode.OK, successMessage);
    }

    private async Task<AuthResponse> CreateAuthResponseAsync(User user)
    {
        var refreshToken = _tokenService.CreateRefreshToken();
        var accessTokenExpiresAt = _tokenService.GetAccessTokenExpiry();
        await _repository.AddRefreshTokenAsync(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = _tokenService.HashRefreshToken(refreshToken),
            SessionVersion = user.SessionVersion,
            ExpiresAt = _tokenService.GetRefreshTokenExpiry()
        });
        await _repository.SaveChangesAsync();

        return new AuthResponse(
            _tokenService.CreateAccessToken(user),
            refreshToken,
            accessTokenExpiresAt,
            new UserResponse(user.Id, user.FullName, user.Email, user.Phone, user.Role));
    }

    private static bool IsValidEmail(string email)
    {
        return Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$");
    }
}