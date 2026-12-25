using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using CarRentalAPI.Models;

namespace CarRentalAPI.Services;

internal static class ContractTemplateRenderer
{
    internal static byte[] RenderDraft(Booking b, BookingContractDocument d)
    {
        using var template = typeof(ContractTemplateRenderer).Assembly.GetManifestResourceStream("CarRentalAPI.Templates.RentalContract.docx")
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
