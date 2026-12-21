using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record CreateNotificationDto(string Title, string Content, string Type, Guid? UserId);

[ApiController]
[Route("notifications")]
[Authorize(Roles = UserRoles.Admin + "," + UserRoles.Customer)]
public class NotificationsController : ControllerBase
{
    private readonly AppDbContext _db;
    public NotificationsController(AppDbContext db) => _db = db;
    private Guid? CurrentUserId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;
    private static object View(Notification n) => new { n.Id, Title = n.Content.Split('\n', 2)[0], Description = n.Content.Contains('\n') ? n.Content[(n.Content.IndexOf('\n') + 1)..] : n.Content, n.Type, n.IsRead, n.CreatedAt };

    [HttpGet]
    public async Task<IActionResult> Mine()
    {
        var id = CurrentUserId();
        if (id is null) return Unauthorized();
        var rows = await _db.Notifications.AsNoTracking().Where(x => x.UserId == id.Value).OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync();
        return Ok(rows.Select(View));
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount([FromQuery] DateTimeOffset? after = null)
    {
        var id = CurrentUserId();
        if (id is null) return Unauthorized();
        var asOf = DateTime.UtcNow;
        var unread = _db.Notifications.AsNoTracking().Where(x => x.UserId == id.Value && !x.IsRead);
        var cutoff = after?.UtcDateTime ?? asOf;
        var counts = await unread.GroupBy(_ => 1).Select(group => new
        {
            Count = group.Count(),
            NewCount = group.Count(x => x.CreatedAt > cutoff)
        }).FirstOrDefaultAsync();
        return Ok(new { count = counts?.Count ?? 0, newCount = counts?.NewCount ?? 0, asOf });
    }

    [HttpPatch("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, [FromQuery] bool isRead = true)
    {
        var uid = CurrentUserId();
        if (uid is null) return Unauthorized();
        var row = await _db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid.Value);
        if (row is null) return NotFound();
        row.IsRead = isRead;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPatch("read-all")]
    public async Task<IActionResult> ReadAll()
    {
        var uid = CurrentUserId();
        if (uid is null) return Unauthorized();
        await _db.Notifications.Where(x => x.UserId == uid.Value && !x.IsRead).ExecuteUpdateAsync(x => x.SetProperty(n => n.IsRead, true));
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var uid = CurrentUserId();
        if (uid is null) return Unauthorized();
        var row = await _db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid.Value);
        if (row is null) return NotFound();
        _db.Notifications.Remove(row);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // Admin sends to one user, or broadcasts to all customers when UserId is null.
    [Authorize(Roles = UserRoles.Admin)]
    [HttpPost]
    public async Task<IActionResult> Create(CreateNotificationDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Title) || string.IsNullOrWhiteSpace(dto.Content)) return BadRequest(new { message = "Vui lòng nhập tiêu đề và nội dung." });
        if (dto.Title.Length > 160 || dto.Content.Length > 4000) return BadRequest(new { message = "Nội dung quá dài." });
        var type = dto.Type?.Trim().ToLowerInvariant() ?? "general";
        if (type is not ("booking" or "payment" or "warning" or "maintenance" or "support" or "general")) return BadRequest(new { message = "Loại thông báo không hợp lệ." });
        var ids = await _db.Users
            .Where(user => dto.UserId.HasValue
                ? user.Id == dto.UserId.Value && user.Role != UserRoles.Staff
                : user.Role == UserRoles.Customer)
            .Select(user => user.Id)
            .ToListAsync();
        if (ids.Count == 0) return NotFound(new { message = "Không tìm thấy người nhận." });
        var now = DateTime.UtcNow;
        _db.Notifications.AddRange(ids.Select(id => new Notification { UserId = id, Type = type, Content = dto.Title.Trim() + "\n" + dto.Content.Trim(), CreatedAt = now }));
        await _db.SaveChangesAsync();

        return Ok(new { sent = ids.Count });
    }
}
