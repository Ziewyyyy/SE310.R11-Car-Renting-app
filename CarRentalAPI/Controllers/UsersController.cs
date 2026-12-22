using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("users")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly IUserProfileService _profileService;

    public UsersController(IUserProfileService profileService)
    {
        _profileService = profileService;
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMyProfile()
    {
        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        return ToActionResult(await _profileService.GetProfileAsync(userId.Value));
    }

    [HttpPut("me")]
    public async Task<IActionResult> UpdateMyProfile(UpdateUserProfileRequest request)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        return ToActionResult(await _profileService.UpdateProfileAsync(userId.Value, request));
    }

    private const int MaxAvatarBytes = 512 * 1024;

    [HttpGet("me/avatar")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> GetMyAvatar([FromServices] AppDbContext db, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not Guid userId)
            return Unauthorized();

        var avatar = await db.Users.Where(user => user.Id == userId)
            .Select(user => new { user.AvatarImage, user.AvatarContentType })
            .SingleOrDefaultAsync(cancellationToken);
        if (avatar?.AvatarImage is null || avatar.AvatarContentType is null)
            return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(avatar.AvatarImage, avatar.AvatarContentType);
    }

    [HttpPut("me/avatar")]
    [RequestSizeLimit(MaxAvatarBytes + 8192)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxAvatarBytes)]
    public async Task<IActionResult> UpdateMyAvatar(
        [FromForm] IFormFile image, [FromServices] AppDbContext db, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not Guid userId)
            return Unauthorized();

        if (image.Length is <= 0 or > MaxAvatarBytes)
            return BadRequest(new { message = "Ảnh phải có dung lượng tối đa 512 KB." });

        using var buffer = new MemoryStream((int)image.Length);
        await image.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();

        // Derive the media type from the bytes. Never serve uploaded SVG or HTML.
        string? contentType = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            ? "image/png"
            : bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" : null;
        if (contentType is null)
            return BadRequest(new { message = "Vui lòng chọn ảnh PNG hoặc JPEG." });

        var count = await db.Users.Where(user => user.Id == userId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(user => user.AvatarImage, bytes)
                .SetProperty(user => user.AvatarContentType, contentType), cancellationToken);

        return count == 0 ? NotFound() : NoContent();
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Customer)]
    [HttpPatch("me/password")]
    public async Task<IActionResult> ChangeMyPassword(ChangePasswordRequest request)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        return ToActionResult(await _profileService.ChangePasswordAsync(userId.Value, request));
    }

    [HttpGet]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? role,
        [FromQuery] string? keyword)
    {
        return ToActionResult(await _profileService.GetAllAsync(role, keyword));
    }

    public record ResetStaffPasswordRequest(string NewPassword);

    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("staff/{id:guid}/password")]
    public async Task<IActionResult> ResetStaffPassword(Guid id, ResetStaffPasswordRequest request,
        [FromServices] AppDbContext db, [FromServices] IPasswordHasher<User> hasher)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 8 || request.NewPassword.Length > 128)
            return BadRequest(new { message = "Mật khẩu phải từ 8 đến 128 ký tự." });
        var employee = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.Staff);
        if (employee is null) return NotFound(new { message = "Không tìm thấy nhân viên." });
        employee.PasswordHash = hasher.HashPassword(employee, request.NewPassword);
        employee.SessionVersion++;
        employee.PasswordResetTokenHash = null;
        employee.PasswordResetExpiresAt = null;
        var tokens = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null).ToListAsync();
        foreach (var token in tokens) token.RevokedAt = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { ActorId = actor, Action = "ResetStaffPassword", EntityName = nameof(User), EntityId = id.ToString() });
        await db.SaveChangesAsync();
        return Ok(new { message = "Đã đặt lại mật khẩu nhân viên." });
    }

    private Guid? GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(value, out var userId) ? userId : null;
    }

    private IActionResult ToActionResult(UserProfileResult result)
    {
        if (result.Profile is not null)
        {
            return StatusCode(result.StatusCode, result.Profile);
        }

        if (result.Profiles is not null)
        {
            return StatusCode(result.StatusCode, result.Profiles);
        }

        return StatusCode(
            result.StatusCode,
            new { message = result.Message });
    }
}
