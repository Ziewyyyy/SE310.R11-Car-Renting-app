using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record SupportStatusDto(string Status, Guid? StaffId);
public record AssignSupportDto(Guid? StaffId);
public record CreateSupportReplyDto(string Content, bool IsInternal);
public record CreateSupportRequestDto(string Title, string Category, string Content);
public record CreateCustomerMessageDto(string Content);

[ApiController]
[Route("support-requests")]
public class SupportRequestsController : ControllerBase
{
    private static readonly string[] AllowedStatuses = { "Open", "InProgress", "Waiting", "Resolved", "Closed" };

    private readonly AppDbContext _db;
    public SupportRequestsController(AppDbContext db) => _db = db;

    // Mã hiển thị cho ticket, ví dụ TK-3F9A2C
    private static string MakeCode(Guid id) => "TK-" + id.ToString("N")[..6].ToUpperInvariant();

    private Guid? GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(value, out var id) ? id : null;
    }

    // ───────────────────────── STAFF / ADMIN ─────────────────────────

    // GET /support-requests?status=
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var query = _db.SupportRequests.AsNoTracking().AsQueryable();

        if (!User.IsInRole(UserRoles.Admin))
        {
            if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
            query = query.Where(ticket => ticket.StaffId == staffId);
        }
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(ticket => ticket.Status == status);

        var q = from s in query
                join c in _db.Users on s.CustomerId equals c.Id
                join st in _db.Users on s.StaffId equals st.Id into staffJoin
                from st in staffJoin.DefaultIfEmpty()
                where status == null || s.Status == status
                orderby s.CreatedAt descending
                select new
                {
                    s.Id,
                    s.Title,
                    s.Category,
                    s.Priority,
                    s.Status,
                    s.CreatedAt,
                    s.StaffId,
                    StaffName = st != null ? st.FullName : null,
                    CustomerId = c.Id,
                    CustomerName = c.FullName,
                    CustomerEmail = c.Email
                };

        var rows = await q.ToListAsync();

        return Ok(rows.Select(r => new
        {
            r.Id,
            Code = MakeCode(r.Id),
            r.Title,
            r.Category,
            r.Priority,
            r.Status,
            r.CreatedAt,
            r.StaffId,
            r.StaffName,
            r.CustomerId,
            r.CustomerName,
            r.CustomerEmail
        }));
    }

    // GET /support-requests/assignees  - danh sách nhân viên để gán
    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("assignees")]
    public async Task<IActionResult> GetAssignees()
    {
        var staff = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRoles.Staff && !u.IsDisabled)
            .OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName })
            .ToListAsync();

        return Ok(staff);
    }

    // GET /support-requests/{id}  - chi tiết + hội thoại
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var s = await _db.SupportRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        var customer = await _db.Users.AsNoTracking()
            .Where(u => u.Id == s.CustomerId)
            .Select(u => new { u.Id, u.FullName, u.Email, u.Phone })
            .FirstOrDefaultAsync();

        var currentUserId = GetCurrentUserId();
        if (!User.IsInRole(UserRoles.Admin) && (currentUserId is null || s.StaffId != currentUserId.Value))
        {
            return NotFound();
        }

        var staffName = s.StaffId == null
            ? null
            : await _db.Users.AsNoTracking()
                .Where(u => u.Id == s.StaffId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync();

        var replies = await (
            from r in _db.SupportReplies.AsNoTracking()
            join u in _db.Users on r.StaffId equals u.Id
            where r.SupportRequestId == id
            orderby r.CreatedAt
            select new
            {
                r.Id,
                r.StaffId,
                StaffName = u.FullName,
                r.Content,
                r.IsInternal,
                r.IsFromCustomer,
                r.CreatedAt
            }).ToListAsync();

        var totalOrders = await _db.Bookings.CountAsync(b => b.CustomerId == s.CustomerId);
        var totalTickets = await _db.SupportRequests.CountAsync(x => x.CustomerId == s.CustomerId);

        // Đơn thuê gần nhất của khách (ticket chưa liên kết trực tiếp với đơn nào)
        var latestBooking = await _db.Bookings.AsNoTracking()
            .Where(b => b.CustomerId == s.CustomerId)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id,
                CarName = b.Car.Name,
                b.PickupDate,
                b.ReturnDate,
                b.Status
            })
            .FirstOrDefaultAsync();

        return Ok(new
        {
            s.Id,
            Code = MakeCode(s.Id),
            HasAttachment = await _db.SupportAttachments.AnyAsync(a => a.SupportRequestId == s.Id),
            s.Title,
            s.Category,
            s.Content,
            s.Priority,
            s.Status,
            s.CreatedAt,
            s.StaffId,
            StaffName = staffName,
            CustomerId = s.CustomerId,
            CustomerName = customer?.FullName ?? "(Đã xoá)",
            CustomerEmail = customer?.Email ?? "",
            CustomerPhone = customer?.Phone ?? "",
            LatestBooking = latestBooking == null ? null : new
            {
                Id = latestBooking.Id,
                Code = "RE-" + latestBooking.Id.ToString("N")[..6].ToUpperInvariant(),
                latestBooking.CarName,
                latestBooking.PickupDate,
                latestBooking.ReturnDate,
                latestBooking.Status
            },
            TotalOrders = totalOrders,
            PreviousTickets = Math.Max(0, totalTickets - 1),
            Replies = replies
        });
    }

    // PATCH /support-requests/{id}/status
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] SupportStatusDto dto)
    {
        if (!AllowedStatuses.Contains(dto.Status))
            return BadRequest(new { message = $"Trạng thái hợp lệ: {string.Join(", ", AllowedStatuses)}" });

        if (GetCurrentUserId() is not Guid currentUserId) return Unauthorized();
        var isAdmin = User.IsInRole(UserRoles.Admin);
        var updated = await _db.SupportRequests
            .Where(ticket => ticket.Id == id && (isAdmin || ticket.StaffId == currentUserId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.Status, dto.Status));
        return updated == 0 ? NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ được phân công." }) : NoContent();
    }

    // PATCH /support-requests/{id}/assign
    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("{id:guid}/assign")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignSupportDto dto)
    {
        var s = await _db.SupportRequests.FindAsync(id);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        if (dto.StaffId is Guid staffId &&
            !await _db.Users.AnyAsync(u => u.Id == staffId && u.Role == UserRoles.Staff && !u.IsDisabled))
            return BadRequest(new { message = "Chỉ gán được cho nhân viên đang hoạt động." });

        s.StaffId = dto.StaffId;
        if (dto.StaffId.HasValue && s.Status == "Open") s.Status = "InProgress";

        await _db.SaveChangesAsync();
        return NoContent();
    }

    // POST /support-requests/{id}/replies  - phản hồi khách hoặc ghi chú nội bộ
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPost("{id:guid}/replies")]
    public async Task<IActionResult> AddReply(Guid id, [FromBody] CreateSupportReplyDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Content))
            return BadRequest(new { message = "Vui lòng nhập nội dung." });
        if (dto.Content.Length > 4000)
            return BadRequest(new { message = "Nội dung tối đa 4000 ký tự." });

        var staffId = GetCurrentUserId();
        if (staffId == null)
            return Unauthorized(new { message = "Không xác định được tài khoản đăng nhập." });

        var s = await _db.SupportRequests.FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        if (!User.IsInRole(UserRoles.Admin) && (staffId is null || s.StaffId != staffId.Value))
        {
            return NotFound();
        }

        if (s.Status == "Closed")
            return BadRequest(new { message = "Yêu cầu đã đóng, không thể phản hồi thêm." });

        var reply = new SupportReply
        {
            SupportRequestId = id,
            StaffId = staffId.Value,
            Content = dto.Content.Trim(),
            IsInternal = dto.IsInternal
        };
        _db.SupportReplies.Add(reply);

        if (!dto.IsInternal)
        {
            _db.Notifications.Add(new Notification { UserId = s.CustomerId, Type = "support", Content = "Hỗ trợ đã phản hồi\nYêu cầu hỗ trợ " + MakeCode(s.Id) + " có phản hồi mới." });
            s.StaffId ??= staffId;
            s.Status = "Waiting"; // đã trả lời, chờ khách phản hồi
        }

        await _db.SaveChangesAsync();
        return Ok(new { reply.Id, reply.CreatedAt });
    }

    // ───────────────────────── CUSTOMER ─────────────────────────

    // POST /support-requests
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public Task<IActionResult> Create([FromBody] CreateSupportRequestDto dto) => CreateTicketAsync(dto, null);

    private const int MaxAttachmentBytes = 512 * 1024;

    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost("with-attachment")]
    [RequestSizeLimit(MaxAttachmentBytes + 32768)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxAttachmentBytes, ValueLengthLimit = 8192)]
    public async Task<IActionResult> CreateWithAttachment([FromForm] CreateSupportRequestDto dto,
        [FromForm] IFormFile image, CancellationToken cancellationToken)
    {
        if (image.Length is <= 0 or > MaxAttachmentBytes)
            return BadRequest(new { message = "Ảnh đính kèm tối đa 512 KB." });

        using var buffer = new MemoryStream((int)image.Length);
        await image.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        string? contentType = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            ? "image/png"
            : bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" : null;
        if (contentType is null)
            return BadRequest(new { message = "Ảnh đính kèm phải là PNG hoặc JPEG." });

        return await CreateTicketAsync(dto, new SupportAttachment { Image = bytes, ContentType = contentType });
    }

    [Authorize]
    [HttpGet("{id:guid}/attachment")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> Attachment(Guid id)
    {
        if (GetCurrentUserId() is not Guid userId) return Unauthorized();
        var isAdmin = User.IsInRole(UserRoles.Admin);
        var isStaff = User.IsInRole(UserRoles.Staff);
        var file = await (from ticket in _db.SupportRequests.AsNoTracking()
                          join attachment in _db.SupportAttachments.AsNoTracking()
                            on ticket.Id equals attachment.SupportRequestId
                          where ticket.Id == id && (isAdmin || (isStaff ? ticket.StaffId == userId : ticket.CustomerId == userId))
                          select attachment).SingleOrDefaultAsync();
        if (file is null) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var name = file.ContentType == "image/png" ? "anh-ho-tro.png" : "anh-ho-tro.jpg";
        return File(file.Image, file.ContentType, name);
    }

    private async Task<IActionResult> CreateTicketAsync(CreateSupportRequestDto dto, SupportAttachment? attachment)
    {
        if (string.IsNullOrWhiteSpace(dto.Title) ||
            string.IsNullOrWhiteSpace(dto.Category) ||
            string.IsNullOrWhiteSpace(dto.Content))
        {
            return BadRequest(new { message = "Vui lòng nhập đầy đủ thông tin." });
        }

        if (dto.Title.Trim().Length > 160 || dto.Category.Trim().Length > 100 || dto.Content.Trim().Length > 4000)
            return BadRequest(new { message = "Chủ đề, danh mục hoặc nội dung vượt quá độ dài cho phép." });

        var customerId = GetCurrentUserId();
        if (customerId == null)
            return Unauthorized(new { message = "Không xác định được tài khoản đăng nhập." });

        var request = new SupportRequest
        {
            CustomerId = customerId.Value,
            Title = dto.Title.Trim(),
            Category = dto.Category.Trim(),
            Content = dto.Content.Trim(),
            Status = "Open",
            Priority = "Medium",
            CreatedAt = DateTime.UtcNow
        };

        _db.SupportRequests.Add(request);
        if (attachment is not null)
        {
            attachment.SupportRequestId = request.Id;
            _db.SupportAttachments.Add(attachment);
        }
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetMine), new { id = request.Id }, new
        {
            request.Id,
            request.Title,
            request.Category,
            request.Content,
            request.Status,
            request.CreatedAt
        });
    }

    // GET /support-requests/mine
    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("mine")]
    public async Task<IActionResult> GetMine()
    {
        var customerId = GetCurrentUserId();
        if (customerId == null)
            return Unauthorized(new { message = "Không xác định được tài khoản đăng nhập." });

        var rows = await _db.SupportRequests
            .AsNoTracking()
            .Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.Category,
                s.Content,
                s.Status,
                s.CreatedAt,
                LastReplyAt = _db.SupportReplies
                    .Where(r => r.SupportRequestId == s.Id && !r.IsInternal)
                    .Max(r => (DateTime?)r.CreatedAt)
            })
            .ToListAsync();

        return Ok(rows.Select(r => new
        {
            r.Id,
            Code = MakeCode(r.Id),
            r.Title,
            r.Category,
            r.Content,
            r.Status,
            r.CreatedAt,
            r.LastReplyAt
        }));
    }

    // GET /support-requests/mine/{id}  - khách xem hội thoại của chính mình (không có ghi chú nội bộ)
    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("mine/{id:guid}")]
    public async Task<IActionResult> GetMineById(Guid id)
    {
        var customerId = GetCurrentUserId();
        if (customerId == null)
            return Unauthorized(new { message = "Không xác định được tài khoản đăng nhập." });

        var s = await _db.SupportRequests.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.CustomerId == customerId);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        var replies = await (
            from r in _db.SupportReplies.AsNoTracking()
            join u in _db.Users on r.StaffId equals u.Id
            where r.SupportRequestId == id && !r.IsInternal
            orderby r.CreatedAt
            select new
            {
                r.Id,
                SenderName = u.FullName,
                r.Content,
                r.IsFromCustomer,
                r.CreatedAt
            }).ToListAsync();

        return Ok(new
        {
            s.Id,
            Code = MakeCode(s.Id),
            HasAttachment = await _db.SupportAttachments.AnyAsync(a => a.SupportRequestId == s.Id),
            s.Title,
            s.Category,
            s.Content,
            s.Status,
            s.CreatedAt,
            Replies = replies
        });
    }

    // POST /support-requests/mine/{id}/messages  - khách nhắn thêm trong ticket
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost("mine/{id:guid}/messages")]
    public async Task<IActionResult> AddCustomerMessage(Guid id, [FromBody] CreateCustomerMessageDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Content))
            return BadRequest(new { message = "Vui lòng nhập nội dung." });
        if (dto.Content.Length > 4000)
            return BadRequest(new { message = "Nội dung tối đa 4000 ký tự." });

        var customerId = GetCurrentUserId();
        if (customerId == null)
            return Unauthorized(new { message = "Không xác định được tài khoản đăng nhập." });

        var s = await _db.SupportRequests
            .FirstOrDefaultAsync(x => x.Id == id && x.CustomerId == customerId);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        if (s.Status == "Closed")
            return BadRequest(new { message = "Yêu cầu đã đóng, vui lòng tạo yêu cầu mới." });

        var message = new SupportReply
        {
            SupportRequestId = id,
            StaffId = customerId.Value,
            Content = dto.Content.Trim(),
            IsFromCustomer = true,
            IsInternal = false
        };
        _db.SupportReplies.Add(message);

        // Khách đã trả lời (hoặc mở lại ticket đã giải quyết) -> nhân viên cần xử lý tiếp
        if (s.Status is "Waiting" or "Resolved")
            s.Status = "InProgress";

        await _db.SaveChangesAsync();
        return Ok(new { message.Id, message.CreatedAt });
    }
}
