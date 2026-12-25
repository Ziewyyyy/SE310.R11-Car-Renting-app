using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public partial class ContractsController
{
    private const int MaxSignedPdf = 10 * 1024 * 1024;

    private async Task<bool> CanPrepareDocument(Booking b)
    {
        if (b.Status != "Confirmed" || await _db.Contracts.AnyAsync(c => c.BookingId == b.Id)) return false;
        if (!await _db.CarHandoverRecords.AnyAsync(r => r.BookingId == b.Id && r.RecordType == "Pickup")) return false;
        var paid = await _db.Payments.Where(p => p.BookingId == b.Id && p.Status == "Success")
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;
        return paid > 0 && paid >= b.AmountDue;
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("documents/{bookingId:guid}/export")]
    public async Task<IActionResult> ExportDocument(Guid bookingId)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        Response.Headers.CacheControl = "no-store";
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var b = await _db.Bookings.Include(b => b.Customer).Include(b => b.Car).SingleOrDefaultAsync(b => b.Id == bookingId);
            if (b is null) return NotFound();
            if (!await CanPrepareDocument(b)) return Conflict(new { message = "Cần xác nhận thanh toán và lưu kiểm tra nhận xe trước khi xuất hợp đồng." });
            var document = await _db.BookingContractDocuments.FindAsync(bookingId);
            if (document == null)
            {
                document = new BookingContractDocument { BookingId = bookingId, ExportedAt = DateTime.UtcNow, ExportedBy = staffId };
                document.Draft = await ContractPdfConverter.ConvertAsync(RenderDraft(b, document), HttpContext.RequestAborted);
                _db.BookingContractDocuments.Add(document);
                await _db.SaveChangesAsync();
            }
            var pdf = await ContractPdfConverter.ConvertAsync(document.Draft, HttpContext.RequestAborted);
            await tx.CommitAsync();
            return File(pdf, "application/pdf", $"HD-{document.ContractId.ToString("N")[..8].ToUpperInvariant()}.pdf");
        }
        catch (ContractPdfException) { return StatusCode(503, new { message = "Không thể xuất PDF. Kiểm tra cấu hình LibreOffice trên máy chủ." }); }
        catch (Exception ex) when (ex is DbUpdateException || BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn vừa thay đổi, hãy tải lại trước khi xuất hợp đồng." });
        }
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("documents/{bookingId:guid}/signed")]
    [RequestSizeLimit(MaxSignedPdf + 65536)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxSignedPdf)]
    public async Task<IActionResult> UploadSignedDocument(Guid bookingId, [FromForm] IFormFile file, [FromForm] bool confirmedSigned)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        if (!confirmedSigned) return BadRequest(new { message = "Nhân viên phải xác nhận bản PDF đã được hai bên ký." });
        if (file == null || file.Length < 10 || file.Length > MaxSignedPdf || !string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Chỉ nhận PDF đã ký, tối đa 10 MB." });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        var bytes = ms.ToArray();
        if (!bytes.AsSpan().StartsWith("%PDF-"u8) || !System.Text.Encoding.ASCII.GetString(bytes, Math.Max(0, bytes.Length - 1024), Math.Min(1024, bytes.Length)).Contains("%%EOF"))
            return BadRequest(new { message = "Tệp PDF không hợp lệ." });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var b = await _db.Bookings.FindAsync(bookingId);
            if (b == null) return NotFound();
            if (!await CanPrepareDocument(b)) return Conflict(new { message = "Đơn không còn đủ điều kiện tải hợp đồng." });
            var document = await _db.BookingContractDocuments.FindAsync(bookingId);
            if (document == null) return Conflict(new { message = "Phải xuất hợp đồng PDF trước." });
            if (document.UploadedAt != null) return Conflict(new { message = "Đã lưu bản ký, không thể ghi đè." });
            document.SignedPdf = bytes;
            document.UploadedAt = DateTime.UtcNow;
            document.UploadedBy = staffId;
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (ex is DbUpdateException || BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Hợp đồng vừa thay đổi, hãy tải lại." });
        }
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet("documents/{bookingId:guid}/draft")]
    public async Task<IActionResult> DownloadDraft(Guid bookingId)
    {
        Response.Headers.CacheControl = "no-store";
        var d = await _db.BookingContractDocuments.AsNoTracking().Where(d => d.BookingId == bookingId)
            .Select(d => new { d.ContractId, d.Draft }).SingleOrDefaultAsync();
        if (d == null) return NotFound();
        try
        {
            var pdf = await ContractPdfConverter.ConvertAsync(d.Draft, HttpContext.RequestAborted);
            return File(pdf, "application/pdf", $"HD-{d.ContractId.ToString("N")[..8].ToUpperInvariant()}.pdf");
        }
        catch (ContractPdfException) { return StatusCode(503, new { message = "Không thể xuất PDF. Kiểm tra cấu hình LibreOffice trên máy chủ." }); }
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet("documents/{bookingId:guid}/signed")]
    public async Task<IActionResult> DownloadSigned(Guid bookingId)
    {
        Response.Headers.CacheControl = "no-store";
        var d = await _db.BookingContractDocuments.AsNoTracking().Where(d => d.BookingId == bookingId && d.UploadedAt != null)
            .Select(d => new { d.ContractId, d.SignedPdf }).SingleOrDefaultAsync();
        return d?.SignedPdf == null ? NotFound() : File(d.SignedPdf, "application/pdf", $"HD-{d.ContractId.ToString("N")[..8].ToUpperInvariant()}-signed.pdf");
    }

    private static byte[] RenderDraft(Booking b, BookingContractDocument d)
    {
        using var template = typeof(ContractsController).Assembly.GetManifestResourceStream("CarRentalAPI.Templates.RentalContract.docx")
            ?? throw new InvalidOperationException("Không tìm thấy mẫu hợp đồng.");
        using var ms = new MemoryStream();
        template.CopyTo(ms);
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        string Money(decimal x) => x.ToString("N0", culture);
        string Date(DateTime x) => x.AddHours(7).ToString("dd/MM/yyyy HH:mm");
        var days = Math.Max(1, (int)Math.Ceiling((b.ReturnDate - b.PickupDate).TotalDays));
        var values = new Dictionary<string, string>
        {
            ["DATE"] = d.ExportedAt.AddHours(7).ToString("dd/MM/yyyy"), ["CODE"] = "HD-" + d.ContractId.ToString("N")[..8].ToUpperInvariant(),
            ["NAME"] = b.Customer.FullName, ["DOB"] = b.Customer.DateOfBirth?.ToString("dd/MM/yyyy") ?? "…………",
            ["ADDRESS"] = b.Customer.Address ?? "…………", ["PHONE"] = b.Customer.Phone, ["EMAIL"] = b.Customer.Email,
            ["CAR"] = b.Car.Name, ["PLATE"] = b.Car.LicensePlate, ["SEATS"] = b.Car.Seats.ToString(), ["COLOR"] = b.Car.Color,
            ["DAYS"] = days.ToString(), ["START"] = Date(b.PickupDate), ["END"] = Date(b.ReturnDate),
            ["PRICE"] = Money(b.TotalAmount / days), ["TOTAL"] = Money(b.TotalAmount),
            ["DEPOSIT"] = b.DepositAmount.HasValue ? Money(b.DepositAmount.Value) : Money(Booking.CalculateDeposit(b.TotalAmount)) + " (đã nằm trong tiền thuê)", ["DUE"] = Money(b.AmountDue)
        };
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("word/document.xml")!;
            XDocument xml;
            using (var stream = entry.Open()) xml = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            foreach (var t in xml.Descendants(w + "t"))
            {
                // Single-pass replacement prevents a customer's text containing a token from being expanded.
                t.Value = System.Text.RegularExpressions.Regex.Replace(t.Value, @"\{\{([A-Z]+)\}\}", m =>
                    values.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
            }
            entry.Delete();
            using var output = zip.CreateEntry("word/document.xml").Open();
            xml.Save(output);
        }
        return ms.ToArray();
    }
}
