using System.Net;
using System.Security.Cryptography;
using System.Text;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

[ApiController]
[AllowAnonymous]
[EnableRateLimiting("auth")]
[Route("auth")]
public class PasswordRecoveryController(AppDbContext db, IPasswordHasher<User> hasher,
    IEmailSender emailSender, IConfiguration configuration, ILogger<PasswordRecoveryController> logger) : ControllerBase
{
    public record ForgotRequest(string Email);
    public record ResetRequest(string Token, string Password);

    [HttpPost("forgot-password")]
    public async Task<IActionResult> Forgot(ForgotRequest request)
    {
        if (!Uri.TryCreate(configuration["Frontend:BaseUrl"], UriKind.Absolute, out var frontend) ||
            !(frontend.Scheme == Uri.UriSchemeHttps || (frontend.IsLoopback && frontend.Scheme == Uri.UriSchemeHttp)))
            return StatusCode(503, new { message = "Dịch vụ khôi phục mật khẩu chưa sẵn sàng." });

        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email && !u.IsDisabled
            && (u.Role == UserRoles.Customer || (u.Role == UserRoles.Admin && u.EmailConfirmed)));
        if (user is not null)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            user.PasswordResetTokenHash = HashToken(token);
            user.PasswordResetExpiresAt = DateTime.UtcNow.AddMinutes(20);
            await db.SaveChangesAsync();

            var link = new Uri(frontend, $"/reset-password?token={token}");
            try
            {
                await emailSender.SendAsync(user.Email, "Đặt lại mật khẩu RENTO",
                    $"<p>Liên kết có hiệu lực 20 phút và chỉ dùng một lần.</p><p><a href=\"{WebUtility.HtmlEncode(link.AbsoluteUri)}\">Đặt lại mật khẩu</a></p><p>Nếu bạn không yêu cầu, hãy bỏ qua email này.</p>");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Password recovery mail delivery failed.");
            }
        }

        return Ok(new { message = "Nếu địa chỉ email hợp lệ, bạn sẽ nhận được liên kết đặt lại mật khẩu." });
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> Reset(ResetRequest request)
    {
        if (request.Password.Length is < 8 or > 128)
            return BadRequest(new { message = "Mật khẩu phải dài từ 8 đến 128 ký tự." });
        if (request.Token.Length != 64 || !request.Token.All(Uri.IsHexDigit))
            return InvalidLink();

        var hash = HashToken(request.Token);
        var now = DateTime.UtcNow;
        var activeToken = db.Users.Where(u => !u.IsDisabled && u.PasswordResetTokenHash == hash &&
            u.PasswordResetExpiresAt > now &&
            (u.Role == UserRoles.Customer || (u.Role == UserRoles.Admin && u.EmailConfirmed)));
        var user = await activeToken.SingleOrDefaultAsync();
        if (user is null) return InvalidLink();

        var password = hasher.HashPassword(user, request.Password);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var changed = await activeToken.ExecuteUpdateAsync(setters => setters
            .SetProperty(u => u.PasswordHash, password)
            .SetProperty(u => u.PasswordResetTokenHash, (string?)null)
            .SetProperty(u => u.PasswordResetExpiresAt, (DateTime?)null)
            .SetProperty(u => u.SessionVersion, u => u.SessionVersion + 1));
        if (changed == 0) return InvalidLink();

        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, now));
        db.AuditLogs.Add(new AuditLog { ActorId = user.Id, Action = "ResetPassword", EntityName = nameof(User), EntityId = user.Id.ToString() });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return NoContent();
    }

    private IActionResult InvalidLink() =>
        BadRequest(new { message = "Liên kết không hợp lệ, đã hết hạn hoặc đã được sử dụng." });

    private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
