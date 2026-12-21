using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("admin/accounts")]
[Authorize(Roles = UserRoles.Admin)]
public class ManagedAccountsController(AppDbContext db, IPasswordHasher<User> hasher) : ControllerBase
{
    public record CreateAccountRequest(
        [Required, StringLength(160)] string FullName,
        [Required, EmailAddress, StringLength(254)] string Email,
        [Required, StringLength(128, MinimumLength = 8)] string Password,
        [Required, StringLength(128)] string AdminPassword);

    public record UpdateAccessRequest(string Role, bool IsDisabled, [Required, StringLength(128)] string AdminPassword);

    [HttpGet]
    public async Task<IActionResult> Accounts([FromQuery] string? keyword)
    {
        var search = keyword?.Trim().ToLowerInvariant() ?? "";
        return Ok(await db.Users.AsNoTracking()
            .Where(user => search == "" || user.Email.ToLower().Contains(search) || user.FullName.ToLower().Contains(search))
            .OrderBy(user => user.Email)
            .Select(user => new { user.Id, user.FullName, user.Email, user.Role, user.IsDisabled })
            .Take(100).ToListAsync());
    }

    [HttpPost("staff")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> CreateStaff(CreateAccountRequest input)
    {
        var admin = await VerifyAdminAsync(input.AdminPassword);
        if (admin is null) return Forbid();
        var email = input.Email.Trim().ToLowerInvariant();
        var user = new User { Email = email, FullName = input.FullName.Trim(), Role = UserRoles.Staff };
        user.PasswordHash = hasher.HashPassword(user, input.Password);
        db.Users.Add(user);
        AddAudit(admin.Id, user.Id, "CreateStaff");
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Email này đã được sử dụng." });
        }
        return Created($"/admin/accounts/{user.Id}", new { user.Id });
    }

    [HttpPatch("{id:guid}/access")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> UpdateAccess(Guid id, UpdateAccessRequest input)
    {
        var admin = await VerifyAdminAsync(input.AdminPassword);
        if (admin is null) return Forbid();
        if (admin.Id == id) return BadRequest(new { message = "Không thể thay đổi quyền hoặc khóa chính tài khoản đang sử dụng." });
        if (input.Role is not (UserRoles.Admin or UserRoles.Staff or UserRoles.Customer))
            return BadRequest(new { message = "Vai trò không hợp lệ." });

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            // Recheck the acting account in the transaction so concurrent demotions cannot remove both administrators.
            var actorIsActive = await db.Users.AnyAsync(u => u.Id == admin.Id && u.Role == UserRoles.Admin && !u.IsDisabled);
            if (!actorIsActive) return Forbid();

            var user = await db.Users.FindAsync(id);
            if (user is null) return NotFound();
            if (user.Role == input.Role && user.IsDisabled == input.IsDisabled) return NoContent();

            var action = $"Access:{user.Role}:{user.IsDisabled}->{input.Role}:{input.IsDisabled}";
            user.Role = input.Role;
            user.IsDisabled = input.IsDisabled;
            user.SessionVersion++;
            user.PasswordResetTokenHash = null;
            user.PasswordResetExpiresAt = null;
            var now = DateTime.UtcNow;
            await db.RefreshTokens.Where(token => token.UserId == id && token.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, now));
            AddAudit(admin.Id, id, action);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (CarRentalAPI.Services.BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Quyền tài khoản vừa thay đổi. Vui lòng tải lại danh sách." });
        }
    }

    public record DeleteAccountRequest([Required, StringLength(128)] string AdminPassword);

    [HttpDelete("{id:guid}")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> DeleteAccount(Guid id, DeleteAccountRequest input)
    {
        var admin = await VerifyAdminAsync(input.AdminPassword);
        if (admin is null) return Forbid();
        if (admin.Id == id) return BadRequest(new { message = "Không thể xóa tài khoản đang sử dụng." });

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            if (!await db.Users.AnyAsync(u => u.Id == admin.Id && u.Role == UserRoles.Admin && !u.IsDisabled))
                return Forbid();
            var user = await db.Users.FindAsync(id);
            if (user is null) return NotFound();
            if (!user.IsDisabled)
                return Conflict(new { message = "Hãy khóa tài khoản trước khi xóa vĩnh viễn." });

            // Session tokens and personal notifications have no accounting value.
            // Other foreign keys intentionally protect rental, support and audit history.
            await db.RefreshTokens.Where(token => token.UserId == id).ExecuteDeleteAsync();
            await db.Notifications.Where(notification => notification.UserId == id).ExecuteDeleteAsync();
            db.Users.Remove(user);
            AddAudit(admin.Id, id, "DeleteAccount");
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation })
        {
            return Conflict(new { message = "Tài khoản có hồ sơ nghiệp vụ cần giữ lại. Có thể khóa tài khoản." });
        }
        catch (Exception ex) when (CarRentalAPI.Services.BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Tài khoản vừa thay đổi. Hãy tải lại danh sách." });
        }
    }

    private async Task<User?> VerifyAdminAsync(string password)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return null;
        var admin = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.Admin && !u.IsDisabled);
        return admin is not null && !string.IsNullOrWhiteSpace(admin.PasswordHash)
            && hasher.VerifyHashedPassword(admin, admin.PasswordHash, password) != PasswordVerificationResult.Failed
            ? admin : null;
    }

    private void AddAudit(Guid adminId, Guid targetId, string action) =>
        db.AuditLogs.Add(new AuditLog { ActorId = adminId, Action = action, EntityName = nameof(User), EntityId = targetId.ToString() });
}
