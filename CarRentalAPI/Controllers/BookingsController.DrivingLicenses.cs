using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public partial class BookingsController
{
    // No static/public URL, no direct access from customers or an anonymous user.
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet("{id:guid}/driving-license")]
    public async Task<IActionResult> GetDrivingLicense(Guid id, CancellationToken cancellationToken)
    {
        if (!GetCurrentUserId().HasValue) return Unauthorized();
        if (!await BookingAccess.VisibleTo(_db.Bookings, User, includePending: true).AnyAsync(b => b.Id == id, cancellationToken)) return Forbid();

        var document = await _db.BookingDrivingLicenses.AsNoTracking()
            .SingleOrDefaultAsync(x => x.BookingId == id, cancellationToken);
        if (document is null)
            return NotFound(new { message = "Chưa có giấy phép lái xe." });

        Response.Headers.CacheControl = "no-store, private";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(document.Content, document.ContentType, document.FileName);
    }

    private static async Task<(BookingDrivingLicense? Document, string? Error)> ReadDrivingLicenseAsync(
        IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return (null, "Vui lòng tải lên giấy phép lái xe.");
        if (file.Length > BookingDrivingLicense.MaxFileSize)
            return (null, "Tệp vượt quá dung lượng 5 MB.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var mediaType = extension switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".pdf" => "application/pdf",
            _ => null
        };
        if (mediaType is null)
            return (null, "Chỉ chấp nhận tệp PNG, JPG hoặc PDF.");

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0 || buffer.Length > BookingDrivingLicense.MaxFileSize)
            return (null, "Tệp không hợp lệ hoặc vượt quá dung lượng 5 MB.");

        var bytes = buffer.ToArray();
        // Do not trust the browser-provided Content-Type or extension alone.
        var validSignature = mediaType switch
        {
            "image/png" => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/jpeg" => bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }),
            "application/pdf" => bytes.AsSpan().StartsWith("%PDF-"u8),
            _ => false
        };
        if (!validSignature)
            return (null, "Nội dung tệp không đúng định dạng giấy phép đã chọn.");

        return (new BookingDrivingLicense
        {
            // Use a controlled filename instead of trusting arbitrary client filenames.
            FileName = "giay-phep-lai-xe" + extension,
            ContentType = mediaType,
            Content = bytes
        }, null);
    }
}
