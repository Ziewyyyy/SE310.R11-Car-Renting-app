using System.Security.Claims;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record CreateReviewRequest(Guid BookingId, int Rating, string Content);
public record EditReviewRequest(int Rating, string Content);
public record ReplyReviewRequest(string Content);
public record ReviewStatusRequest(string Status);

[ApiController]
[Route("reviews")]
[Authorize]
public class ReviewsController : ControllerBase
{
    private readonly AppDbContext _db;
    public ReviewsController(AppDbContext db) => _db = db;

    private Guid? CurrentUserId => Guid.TryParse(
        User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value,
        out var id) ? id : null;

    [HttpGet("eligible")]
    [Authorize(Roles = UserRoles.Customer)]
    public async Task<IActionResult> Eligible()
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        var rows = await _db.Bookings.AsNoTracking()
            .Where(b => b.CustomerId == userId && b.Status == "Completed"
                && !_db.Reviews.Any(r => r.BookingId == b.Id))
            .OrderByDescending(b => b.ActualReturnDate ?? b.ReturnDate)
            .Select(b => new { b.Id, b.CarId, CarName = b.Car.Name,
                CompletedAt = b.ActualReturnDate ?? b.ReturnDate })
            .ToListAsync();
        return Ok(rows);
    }

    [HttpGet("mine")]
    [Authorize(Roles = UserRoles.Customer)]
    public async Task<IActionResult> Mine()
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        return Ok(await _db.Reviews.AsNoTracking()
            .Where(r => r.CustomerId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Id, r.BookingId, r.CarId, CarName = _db.Cars.Where(c => c.Id == r.CarId).Select(c => c.Name).FirstOrDefault(),
                r.Rating, r.Content, r.CreatedAt, r.Status, r.AdminReply, r.RepliedAt })
            .ToListAsync());
    }

    [HttpPost]
    [Authorize(Roles = UserRoles.Customer)]
    public async Task<IActionResult> Create(CreateReviewRequest input)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        if (input.Rating is < 1 or > 5) return BadRequest(new { message = "Số sao phải từ 1 đến 5." });
        var content = input.Content?.Trim() ?? "";
        if (content.Length is < 10 or > 2000)
            return BadRequest(new { message = "Nội dung phải dài từ 10 đến 2000 ký tự." });
        var booking = await _db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == input.BookingId && b.CustomerId == userId);
        if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê của bạn." });
        if (booking.Status != "Completed") return Conflict(new { message = "Chỉ đánh giá sau khi đơn đã hoàn tất." });
        if (await _db.Reviews.AnyAsync(r => r.BookingId == booking.Id))
            return Conflict(new { message = "Đơn thuê này đã được đánh giá." });

        var review = new Review { CustomerId = userId, CarId = booking.CarId,
            BookingId = booking.Id, Rating = input.Rating, Content = content, Status = "Pending" };
        _db.Reviews.Add(review);
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Conflict(new { message = "Đơn thuê đã được đánh giá hoặc dữ liệu bị trùng." }); }
        return Created($"/reviews/{review.Id}", new { review.Id, review.Status });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = UserRoles.Customer)]
    public async Task<IActionResult> Edit(Guid id, EditReviewRequest input)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        var content = input.Content?.Trim() ?? "";
        if (input.Rating is < 1 or > 5 || content.Length is < 10 or > 2000)
            return BadRequest(new { message = "Chọn từ 1 đến 5 sao và nhập nhận xét từ 10 đến 2000 ký tự." });

        var updated = await _db.Reviews.Where(r => r.Id == id && r.CustomerId == userId &&
                r.Status != "Hidden" &&
                _db.Bookings.Any(b => b.Id == r.BookingId && b.CustomerId == userId && b.Status == "Completed"))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Rating, input.Rating)
                .SetProperty(r => r.Content, content)
                .SetProperty(r => r.Status, "Pending")
                .SetProperty(r => r.AdminReply, "")
                .SetProperty(r => r.RepliedAt, (DateTime?)null));
        return updated == 0 ? NotFound(new { message = "Không tìm thấy đánh giá có thể sửa." }) : NoContent();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = UserRoles.Customer + "," + UserRoles.Admin)]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        var isAdmin = User.IsInRole(UserRoles.Admin);
        var deleted = await _db.Reviews.Where(r => r.Id == id && (isAdmin || r.CustomerId == userId))
            .ExecuteDeleteAsync();
        return deleted == 0 ? NotFound() : NoContent();
    }

    [HttpGet("admin")]
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    public async Task<IActionResult> All()
    {
        var rows = await _db.Reviews.AsNoTracking().OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Id, r.BookingId, r.CustomerId,
                CustomerName = _db.Users.Where(u => u.Id == r.CustomerId).Select(u => u.FullName).FirstOrDefault(),
                CarName = _db.Cars.Where(c => c.Id == r.CarId).Select(c => c.Name).FirstOrDefault(),
                r.Rating, r.Content, r.CreatedAt, r.Status, r.AdminReply, r.RepliedAt })
            .ToListAsync();
        return Ok(rows);
    }

    [HttpGet("{id:guid}/customer-avatar")]
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> CustomerAvatar(Guid id)
    {
        var avatar = await (from review in _db.Reviews.AsNoTracking()
                            join customer in _db.Users.AsNoTracking() on review.CustomerId equals customer.Id
                            where review.Id == id
                            select new { customer.AvatarImage, customer.AvatarContentType }).SingleOrDefaultAsync();
        if (avatar?.AvatarImage is null || avatar.AvatarContentType is not ("image/png" or "image/jpeg"))
            return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(avatar.AvatarImage, avatar.AvatarContentType);
    }

    [HttpPut("{id:guid}/reply")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> Reply(Guid id, ReplyReviewRequest input)
    {
        var content = input.Content?.Trim() ?? "";
        if (content.Length is < 2 or > 2000) return BadRequest(new { message = "Phản hồi cần 2-2000 ký tự." });
        var review = await _db.Reviews.FindAsync(id);
        if (review == null) return NotFound();
        review.AdminReply = content;
        review.RepliedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/status")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> ChangeStatus(Guid id, ReviewStatusRequest input)
    {
        if (input.Status is not ("Pending" or "Approved" or "Hidden"))
            return BadRequest(new { message = "Trạng thái không hợp lệ." });
        var review = await _db.Reviews.FindAsync(id);
        if (review == null) return NotFound();
        review.Status = input.Status;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("car/{carId:guid}")]
    public async Task<IActionResult> PublicByCar(Guid carId)
    {
        var reviews = await _db.Reviews.AsNoTracking()
            .Where(r => r.CarId == carId && r.Status == "Approved")
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Rating, r.Content, r.CreatedAt, r.AdminReply,
                CustomerName = _db.Users.Where(u => u.Id == r.CustomerId).Select(u => u.FullName).FirstOrDefault() })
            .ToListAsync();
        return Ok(new { averageRating = reviews.Count == 0 ? 0 : reviews.Average(r => r.Rating), count = reviews.Count, reviews });
    }
}
