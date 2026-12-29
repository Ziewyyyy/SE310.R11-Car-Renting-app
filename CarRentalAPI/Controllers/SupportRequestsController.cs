using CarRentalAPI.Services;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record SupportStatusDto(string Status, Guid? StaffId);
public record AssignSupportDto(Guid? StaffId);
public record CreateSupportReplyDto(string Content, bool IsInternal);
public record CreateSupportRequestDto(string Title, string Category, string Content, Guid? BookingId = null);
public record CreateCustomerMessageDto(string Content);
public record LinkSupportBookingDto(Guid BookingId);

[ApiController]
[Route("support-requests")]
public class SupportRequestsController : ControllerBase
{
    private static readonly string[] AllowedStatuses = { "Open", "InProgress", "Waiting", "Resolved", "Closed" };

    private readonly AppDbContext _db;
    private readonly NotificationPublisher _publisher;
    public SupportRequestsController(AppDbContext db, NotificationPublisher publisher)
    {
        _db = db;
        _publisher = publisher;
    }

    // Mã hiển thị cho ticket, ví dụ TK-3F9A2C
    private static string MakeCode(Guid id) => "TK-" + id.ToString("N")[..6].ToUpperInvariant();

    private Guid? GetCurrentUserId() => Common.UserId(User);

    // ───────────────────────── STAFF / ADMIN ─────────────────────────

    // GET /support-requests?status=
    [Authorize(Roles = UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        var query = BookingAccess.StaffTickets(_db, staffId).AsNoTracking();

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(ticket => ticket.Status == status);

        var q = from s in query
                join c in _db.Users on s.CustomerId equals c.Id
                join st in _db.Users on s.StaffId equals st.Id into staffJoin
                from st in staffJoin.DefaultIfEmpty()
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
                    s.BookingId,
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
            r.BookingId,
            r.StaffName,
            r.CustomerId,
            r.CustomerName,
            r.CustomerEmail
        }));
    }

    // GET /support-requests/assignees  - danh sách nhân viên để gán
    [Authorize(Roles = UserRoles.Staff)]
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
    [Authorize(Roles = UserRoles.Staff)]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var s = await BookingAccess.StaffTickets(_db, actor).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        var customer = await _db.Users.AsNoTracking()
            .Where(u => u.Id == s.CustomerId)
            .Select(u => new { u.Id, u.FullName, u.Email, u.Phone })
            .FirstOrDefaultAsync();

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

        var visibleBookings = BookingAccess.ForStaff(_db.Bookings, actor);
        var totalOrders = await visibleBookings.CountAsync(b => b.CustomerId == s.CustomerId);
        var totalTickets = await BookingAccess.StaffTickets(_db, actor).CountAsync(x => x.CustomerId == s.CustomerId);

        // Never show another employee's booking in the support sidebar.
        var latestBooking = await visibleBookings.AsNoTracking()
            .Where(b => b.CustomerId == s.CustomerId && (s.BookingId == null || b.Id == s.BookingId))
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
            s.BookingId,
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

    [Authorize(Roles = UserRoles.Staff)]
    [HttpGet("{id:guid}/customer-avatar")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> CustomerAvatar(Guid id)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var avatar = await (from ticket in BookingAccess.StaffTickets(_db, actor).AsNoTracking()
                            join customer in _db.Users.AsNoTracking() on ticket.CustomerId equals customer.Id
                            where ticket.Id == id
                            select new { customer.AvatarImage, customer.AvatarContentType }).SingleOrDefaultAsync();
        if (avatar?.AvatarImage is null || avatar.AvatarContentType is not ("image/png" or "image/jpeg"))
            return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(avatar.AvatarImage, avatar.AvatarContentType);
    }

    // PATCH /support-requests/{id}/status
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] SupportStatusDto dto)
    {
        if (!AllowedStatuses.Contains(dto.Status))
            return BadRequest(new { message = $"Trạng thái hợp lệ: {string.Join(", ", AllowedStatuses)}" });

        if (GetCurrentUserId() is not Guid currentUserId) return Unauthorized();
        var updated = await BookingAccess.StaffTickets(_db, currentUserId)
            .Where(ticket => ticket.Id == id && ticket.Status != "Closed")
            .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.Status, dto.Status).SetProperty(ticket => ticket.StaffId, currentUserId));
        if (updated != 0) return NoContent();
        return await BookingAccess.StaffTickets(_db, currentUserId).AnyAsync(ticket => ticket.Id == id)
            ? Conflict(new { message = "Yêu cầu đã đóng." })
            : NotFound(new { message = "Bạn không phụ trách yêu cầu này." });
    }

    // PATCH /support-requests/{id}/assign
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPatch("{id:guid}/assign")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignSupportDto dto)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var s = await BookingAccess.StaffTickets(_db, actor).AsNoTracking().SingleOrDefaultAsync(t => t.Id == id);
        if (s == null) return NotFound(new { message = "Bạn không phụ trách yêu cầu này." });
        if (s.BookingId != null) return Conflict(new { message = "Hỗ trợ đơn thuê luôn do nhân viên phụ trách đơn xử lý, không được chuyển giao tại đây." });

        if (dto.StaffId is Guid staffId &&
            !await _db.Users.AnyAsync(u => u.Id == staffId && u.Role == UserRoles.Staff && !u.IsDisabled))
            return BadRequest(new { message = "Chỉ gán được cho nhân viên đang hoạt động." });

        var updated = await BookingAccess.StaffTickets(_db, actor).Where(ticket => ticket.Id == id && ticket.BookingId == null && ticket.Status != "Closed")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(ticket => ticket.StaffId, dto.StaffId)
                .SetProperty(ticket => ticket.Status, ticket => dto.StaffId.HasValue && ticket.Status == "Open" ? "InProgress" : ticket.Status));
        return updated == 0 ? Conflict(new { message = "Yêu cầu đã đóng." }) : NoContent();
    }

    // POST /support-requests/{id}/replies  - phản hồi khách hoặc ghi chú nội bộ
    [Authorize(Roles = UserRoles.Staff)]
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

        var s = await BookingAccess.StaffTickets(_db, staffId).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });


        if (s.Status == "Closed")
            return BadRequest(new { message = "Yêu cầu đã đóng, không thể phản hồi thêm." });

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var updated = await BookingAccess.StaffTickets(_db, staffId).Where(ticket => ticket.Id == id && ticket.Status != "Closed")
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(ticket => ticket.StaffId, staffId)
                    .SetProperty(ticket => ticket.Status, ticket => dto.IsInternal ? ticket.Status : "Waiting"));
            if (updated == 0) return Conflict(new { message = "Yêu cầu đã đóng." });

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
                _publisher.Add(s.CustomerId, "support", "Hỗ trợ đã phản hồi", "Yêu cầu hỗ trợ " + MakeCode(s.Id) + " có phản hồi mới.");
            }

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { reply.Id, reply.CreatedAt });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Yêu cầu vừa thay đổi. Vui lòng tải lại." });
        }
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
        IFormFile image, CancellationToken cancellationToken)
    {
        if (image.Length is <= 0 or > MaxAttachmentBytes)
            return BadRequest(new { message = "Ảnh đính kèm tối đa 512 KB." });

        using var buffer = new MemoryStream((int)image.Length);
        await image.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        string? contentType = ImageContent.Detect(bytes);
        if (contentType is null)
            return BadRequest(new { message = "Ảnh đính kèm phải là PNG hoặc JPEG." });

        return await CreateTicketAsync(dto, new SupportAttachment { Image = bytes, ContentType = contentType });
    }

    [Authorize(Roles = UserRoles.Staff + "," + UserRoles.Customer)]
    [HttpGet("{id:guid}/attachment")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> Attachment(Guid id)
    {
        if (GetCurrentUserId() is not Guid userId) return Unauthorized();
        var isStaff = User.IsInRole(UserRoles.Staff);
        var visibleTickets = isStaff ? BookingAccess.StaffTickets(_db, userId) : _db.SupportRequests.Where(t => t.CustomerId == userId);
        var file = await (from ticket in visibleTickets.AsNoTracking()
                          join attachment in _db.SupportAttachments.AsNoTracking()
                            on ticket.Id equals attachment.SupportRequestId
                          where ticket.Id == id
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

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            Booking? booking = null;
            if (dto.BookingId is Guid bookingId)
            {
                booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId && b.CustomerId == customerId.Value);
                if (booking is null) return NotFound(new { message = "Không tìm thấy đơn thuê của bạn." });
                if (booking.Status == "Cancelled" && booking.AssignedStaffId == null)
                    return BadRequest(new { message = "Đơn đã hủy chưa có nhân viên phụ trách. Hãy gửi hỗ trợ chung." });
            }
            else
            {
                var open = await BookingAccess.OpenBookings(_db, customerId.Value).AsNoTracking().Take(2).ToListAsync();
                if (open.Count > 1)
                    return BadRequest(new { message = "Bạn có nhiều đơn đang xử lý. Vui lòng chọn đơn cần hỗ trợ." });
                booking = open.SingleOrDefault();
                if (booking is null && dto.Category.Trim() != "Khác")
                {
                    var historical = await _db.Bookings.AsNoTracking()
                        .Where(b => b.CustomerId == customerId.Value && b.Status != "Cancelled")
                        .OrderByDescending(b => b.CreatedAt).Take(2).ToListAsync();
                    if (historical.Count > 1)
                        return BadRequest(new { message = "Vui lòng chọn đơn thuê cần hỗ trợ." });
                    booking = historical.SingleOrDefault();
                }
            }

            var request = new SupportRequest
            {
                CustomerId = customerId.Value,
                BookingId = booking?.Id,
                StaffId = booking?.AssignedStaffId,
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
            await transaction.CommitAsync();

            return CreatedAtAction(nameof(GetMine), new { id = request.Id }, new
            {
                request.Id,
                request.Title,
                request.Category,
                request.Content,
                request.Status,
                request.BookingId,
                request.CreatedAt
            });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê vừa thay đổi. Vui lòng gửi lại yêu cầu hỗ trợ." });
        }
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
                s.BookingId,
                StaffName = _db.Users.Where(u => u.Id == (s.BookingId == null ? s.StaffId :
                    _db.Bookings.Where(b => b.Id == s.BookingId).Select(b => b.AssignedStaffId).FirstOrDefault())).Select(u => u.FullName).FirstOrDefault(),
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
            r.BookingId,
            r.StaffName,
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
            s.BookingId,
            StaffName = await _db.Users.Where(u => u.Id == (s.BookingId == null ? s.StaffId :
                _db.Bookings.Where(b => b.Id == s.BookingId).Select(b => b.AssignedStaffId).FirstOrDefault())).Select(u => u.FullName).FirstOrDefaultAsync(),
            s.CreatedAt,
            Replies = replies
        });
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpPatch("mine/{id:guid}/booking")]
    public async Task<IActionResult> LinkMine(Guid id, LinkSupportBookingDto dto)
    {
        if (GetCurrentUserId() is not Guid customerId) return Unauthorized();
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == dto.BookingId && b.CustomerId == customerId);
            if (booking is null) return NotFound();
            if (booking.Status == "Cancelled" && booking.AssignedStaffId == null)
                return BadRequest(new { message = "Đơn đã hủy chưa có nhân viên phụ trách." });
            var changed = await _db.SupportRequests.Where(s => s.Id == id && s.CustomerId == customerId &&
                    s.BookingId == null && s.Status != "Closed")
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.BookingId, (Guid?)booking.Id)
                    .SetProperty(s => s.StaffId, booking.AssignedStaffId));
            if (changed == 0) return Conflict(new { message = "Yêu cầu đã đóng hoặc đã liên kết với đơn thuê." });
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Dữ liệu vừa thay đổi. Vui lòng thử lại." });
        }
    }

    // PATCH /support-requests/mine/{id}/close - khách chỉ được đóng yêu cầu của mình.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPatch("mine/{id:guid}/close")]
    public async Task<IActionResult> CloseMine(Guid id)
    {
        if (GetCurrentUserId() is not Guid customerId) return Unauthorized();

        var owned = _db.SupportRequests.Where(ticket => ticket.Id == id && ticket.CustomerId == customerId);
        var updated = await owned.Where(ticket => ticket.Status != "Closed")
            .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.Status, "Closed"));
        if (updated == 0 && !await owned.AnyAsync())
            return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        return NoContent();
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

        var s = await _db.SupportRequests.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.CustomerId == customerId);
        if (s == null) return NotFound(new { message = "Không tìm thấy yêu cầu hỗ trợ." });

        if (s.Status == "Closed")
            return BadRequest(new { message = "Yêu cầu đã đóng, vui lòng tạo yêu cầu mới." });

        await using var transaction = await _db.Database.BeginTransactionAsync();
        var updated = await _db.SupportRequests.Where(ticket => ticket.Id == id && ticket.CustomerId == customerId && ticket.Status != "Closed")
            .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.Status,
                ticket => ticket.Status == "Waiting" || ticket.Status == "Resolved" ? "InProgress" : ticket.Status));
        if (updated == 0) return Conflict(new { message = "Yêu cầu đã đóng, vui lòng tạo yêu cầu mới." });

        var message = new SupportReply
        {
            SupportRequestId = id,
            StaffId = customerId.Value,
            Content = dto.Content.Trim(),
            IsFromCustomer = true,
            IsInternal = false
        };
        _db.SupportReplies.Add(message);

        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(new { message.Id, message.CreatedAt });
    }
}
