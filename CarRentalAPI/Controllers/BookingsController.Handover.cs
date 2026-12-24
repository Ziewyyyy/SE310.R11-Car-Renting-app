using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public partial class BookingsController
{
    private const int MaxPhotoBytes = 512 * 1024;
    private const int MaxHandoverBytes = 4 * MaxPhotoBytes + 32 * 1024;

    public sealed class HandoverForm
    {
        public int Mileage { get; set; }
        public string? ConditionNotes { get; set; }
        public string CarStatus { get; set; } = "Available";
        public decimal LateFee { get; set; }
        public decimal DamageFee { get; set; }
        public IFormFile? Front { get; set; }
        public IFormFile? Rear { get; set; }
        public IFormFile? Left { get; set; }
        public IFormFile? Right { get; set; }
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("{id:guid}/return-with-photos")]
    [RequestSizeLimit(MaxHandoverBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxPhotoBytes)]
    public async Task<IActionResult> ReturnWithPhotos(Guid id, [FromForm] HandoverForm form, CancellationToken token)
    {
        var (photos, error) = await ReadPhotosAsync(form, token);
        if (error is not null) return BadRequest(new { message = error });

        return await CompleteReturnAsync(id, new ReturnCarDto(form.Mileage, form.ConditionNotes,
            null, form.CarStatus, form.LateFee, form.DamageFee), photos);
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("{id:guid}/pickup-inspection")]
    [RequestSizeLimit(MaxHandoverBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxPhotoBytes)]
    public async Task<IActionResult> PickupInspection(Guid id, [FromForm] HandoverForm form, CancellationToken token)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        if (form.Mileage < 0 || form.ConditionNotes?.Length > 2000 || form.LateFee != 0 || form.DamageFee != 0)
            return BadRequest(new { message = "Số km hoặc nội dung biên bản không hợp lệ." });
        var (photos, error) = await ReadPhotosAsync(form, token);
        if (error is not null) return BadRequest(new { message = error });
        if (photos.Count == 0) return BadRequest(new { message = "Vui lòng thêm ít nhất một ảnh bàn giao." });

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        try
        {
            var booking = await _db.Bookings.Include(b => b.Car).SingleOrDefaultAsync(b => b.Id == id, token);
            if (booking is null) return NotFound();
            // New workflow: check the car after confirmed payment, before signing the contract.
            // Previously delivered rentals can still record their missing legacy inspection.
            var hasContract = await _db.Contracts.AnyAsync(c => c.BookingId == id, token);
            var legacy = booking.Status is ("Active" or "InProgress" or "ReturnRequested") &&
                await _db.Contracts.AnyAsync(c => c.BookingId == id && c.Status == "Active", token);
            if (!(booking.Status == "Confirmed" && !hasContract) && !legacy)
                return Conflict(new { message = "Chỉ kiểm tra nhận xe cho đơn đã xác nhận và chưa giao xe." });
            if (await _db.CarHandoverRecords.AnyAsync(r => r.BookingId == id &&
                    (r.RecordType == "Pickup" || r.RecordType == "Return"), token))
                return Conflict(new { message = "Đơn đã có biên bản kiểm tra." });
            var paid = await _db.Payments.Where(p => p.BookingId == id && p.Status == "Success")
                .SumAsync(p => (decimal?)p.Amount, token) ?? 0m;
            if (paid < booking.AmountDue)
                return Conflict(new { message = "Phải xác nhận đủ thanh toán trước khi kiểm tra nhận xe." });
            if (form.Mileage < booking.Car.Mileage)
                return BadRequest(new { message = "Số km mới không thể thấp hơn số đang lưu của xe." });

            AddHandover(new CarHandoverRecord
            {
                BookingId = id, RecordType = "Pickup", StaffId = staffId,
                Mileage = form.Mileage, ConditionNotes = form.ConditionNotes?.Trim() ?? ""
            }, photos);
            await _db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return NoContent();
        }
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê vừa thay đổi. Hãy tải lại trước khi thử lại." });
        }
    }

    [Authorize]
    [HttpGet("{id:guid}/handovers")]
    public async Task<IActionResult> Handovers(Guid id)
    {
        if (!await CanReadHandoverAsync(id)) return NotFound();
        var records = await _db.CarHandoverRecords.AsNoTracking().Where(record => record.BookingId == id)
            .OrderBy(record => record.RecordedAt)
            .Select(record => new
            {
                record.RecordType, record.Mileage, record.ConditionNotes, record.RecordedAt,
                record.LateFee, record.DamageFee,
                Photos = _db.HandoverPhotos.Where(photo => photo.HandoverId == record.Id)
                    .Select(photo => new { photo.Id, photo.Position }).ToList()
            }).ToListAsync();
        return Ok(records);
    }

    [Authorize]
    [ResponseCache(NoStore = true)]
    [HttpGet("{id:guid}/handover-photos/{photoId:guid}")]
    public async Task<IActionResult> HandoverPhoto(Guid id, Guid photoId)
    {
        if (!await CanReadHandoverAsync(id)) return NotFound();
        var photo = await _db.HandoverPhotos.AsNoTracking().SingleOrDefaultAsync(p => p.Id == photoId &&
            _db.CarHandoverRecords.Any(r => r.Id == p.HandoverId && r.BookingId == id));
        if (photo is null) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(photo.Content, photo.ContentType, photo.Position + (photo.ContentType == "image/png" ? ".png" : ".jpg"));
    }

    private Task<bool> CanReadHandoverAsync(Guid id)
    {
        var actor = GetCurrentUserId();
        var canManage = User.IsInRole(UserRoles.Admin) || User.IsInRole(UserRoles.Staff);
        return _db.Bookings.AnyAsync(booking => booking.Id == id && (canManage || booking.CustomerId == actor));
    }

    private void AddHandover(CarHandoverRecord record, List<HandoverPhoto> photos)
    {
        foreach (var photo in photos) photo.HandoverId = record.Id;
        _db.CarHandoverRecords.Add(record);
        _db.HandoverPhotos.AddRange(photos);
        _db.AuditLogs.Add(new AuditLog
        {
            ActorId = record.StaffId, EntityName = nameof(CarHandoverRecord),
            EntityId = record.Id.ToString(), Action = $"Record{record.RecordType}"
        });
    }

    private static bool ValidFee(decimal fee) => fee is >= 0 and <= 1_000_000_000 && decimal.Truncate(fee) == fee;

    private static async Task<(List<HandoverPhoto> Photos, string? Error)> ReadPhotosAsync(HandoverForm form, CancellationToken token)
    {
        List<HandoverPhoto> photos = [];
        foreach (var (position, file) in new[] { ("Front", form.Front), ("Rear", form.Rear), ("Left", form.Left), ("Right", form.Right) })
        {
            if (file is null) continue;
            if (file.Length is <= 0 or > MaxPhotoBytes) return ([], "Mỗi ảnh phải có dung lượng tối đa 512 KB.");

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, token);
            var bytes = buffer.ToArray();
            var png = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            if (!png && !bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }))
                return ([], "Chỉ chấp nhận ảnh PNG hoặc JPEG.");
            photos.Add(new HandoverPhoto
            {
                Position = position, Content = bytes, ContentType = png ? "image/png" : "image/jpeg"
            });
        }

        return (photos, null);
    }
}
