using System.ComponentModel.DataAnnotations;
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
    public async Task<IActionResult> CreateStaff(CreateAccountRequest input, CancellationToken cancellationToken)
    {
        var admin = await VerifyAdminAsync(input.AdminPassword);
        if (admin is null) return Forbid();
        return await CreateStaffAccountAsync(admin.Id, input.FullName, input.Email, null, input.Password,
            legacyResponse: false, cancellationToken: cancellationToken);
    }

    // Compatibility route used by the existing StaffAccounts page.
    public record CreateStaffRequest(string FullName, string Email, string? Phone, string Password);

    [HttpPost("/users/staff")]
    [EnableRateLimiting("auth")]
    public Task<IActionResult> CreateStaffLegacy(CreateStaffRequest request, CancellationToken cancellationToken)
    {
        if (Common.UserId(User) is not Guid actor)
            return Task.FromResult<IActionResult>(Unauthorized());
        return CreateStaffAccountAsync(actor, request.FullName, request.Email, request.Phone, request.Password,
            legacyResponse: true, cancellationToken: cancellationToken);
    }

    private async Task<IActionResult> CreateStaffAccountAsync(Guid actor, string fullName, string inputEmail,
        string? inputPhone, string password, bool legacyResponse, CancellationToken cancellationToken)
    {
        var name = fullName?.Trim() ?? "";
        var email = inputEmail?.Trim().ToLowerInvariant() ?? "";
        var phone = inputPhone?.Trim() ?? "";
        var maxName = legacyResponse ? 150 : 160;
        if (name.Length < 1 || name.Length > maxName || email.Length > 254 ||
            !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") || phone.Length > 30)
            return BadRequest(new { message = "Họ tên, email hoặc số điện thoại không hợp lệ." });
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 8 or > 128)
            return BadRequest(new { message = "Mật khẩu phải từ 8 đến 128 ký tự." });

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        try
        {
            if (!await db.Users.AnyAsync(u => u.Id == actor && u.Role == UserRoles.Admin && !u.IsDisabled, cancellationToken))
                return Forbid();
            if (await db.Users.AnyAsync(u => u.Email.ToLower() == email, cancellationToken))
                return Conflict(new { message = "Email đã được sử dụng." });

            var employee = new User { FullName = name, Email = email, Phone = phone, Role = UserRoles.Staff };
            employee.PasswordHash = hasher.HashPassword(employee, password);
            db.Users.Add(employee);
            AddAudit(actor, employee.Id, "CreateStaff");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (legacyResponse)
                return StatusCode(201, new { employee.Id, employee.FullName, employee.Email, employee.Phone, employee.Role });
            return Created($"/admin/accounts/{employee.Id}", new { employee.Id });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex) ||
            ex is DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } })
        {
            return Conflict(new { message = "Email đã được sử dụng hoặc dữ liệu vừa thay đổi. Vui lòng thử lại." });
        }
    }

    public record ResetStaffPasswordRequest(string NewPassword);

    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("/users/staff/{id:guid}/password")]
    public async Task<IActionResult> ResetStaffPassword(Guid id, ResetStaffPasswordRequest request)
    {
        if (Common.UserId(User) is not Guid actor) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 8 || request.NewPassword.Length > 128)
            return BadRequest(new { message = "Mật khẩu phải từ 8 đến 128 ký tự." });
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            if (!await db.Users.AnyAsync(u => u.Id == actor && u.Role == UserRoles.Admin && !u.IsDisabled))
                return Forbid();
            var employee = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.Staff);
            if (employee is null) return NotFound(new { message = "Không tìm thấy nhân viên." });
            employee.PasswordHash = hasher.HashPassword(employee, request.NewPassword);
            await RevokeSessionsAsync(employee);
            AddAudit(actor, id, "ResetStaffPassword");
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { message = "Đã đặt lại mật khẩu nhân viên." });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Tài khoản vừa thay đổi. Vui lòng thử lại." });
        }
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
            await RevokeSessionsAsync(user);
            AddAudit(admin.Id, id, action);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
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
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Tài khoản vừa thay đổi. Hãy tải lại danh sách." });
        }
    }

    private async Task RevokeSessionsAsync(User user)
    {
        user.SessionVersion++;
        user.PasswordResetTokenHash = null;
        user.PasswordResetExpiresAt = null;
        var now = DateTime.UtcNow;
        await db.RefreshTokens.Where(token => token.UserId == user.Id && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, now));
    }

    private async Task<User?> VerifyAdminAsync(string password)
    {
        if (Common.UserId(User) is not Guid id) return null;
        var admin = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.Admin && !u.IsDisabled);
        return admin is not null && !string.IsNullOrWhiteSpace(admin.PasswordHash)
            && hasher.VerifyHashedPassword(admin, admin.PasswordHash, password) != PasswordVerificationResult.Failed
            ? admin : null;
    }

    private void AddAudit(Guid adminId, Guid targetId, string action) =>
        db.AuditLogs.Add(new AuditLog { ActorId = adminId, Action = action, EntityName = nameof(User), EntityId = targetId.ToString() });
}
