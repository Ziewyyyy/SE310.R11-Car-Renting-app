using System.Globalization;
using System.Text.Json;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CarRentalAPI.Services;

public static class ReportPdfRenderer
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private sealed record RevenueRow(string Month, decimal Revenue);
    private sealed record StatusRow(string Status, int Count);
    private sealed record CarRow(string Name, int Bookings, decimal Amount);
    private sealed record Snapshot(DateTime From, DateTime To, decimal TotalRevenue,
        List<RevenueRow> RevenueByMonth, List<StatusRow> BookingsByStatus, List<CarRow> TopCars);

    private static string Money(decimal value) => value.ToString("N0", Vi) + " đ";
    private static string Status(string value) => value switch
    {
        "Pending" => "Chờ xác nhận", "Confirmed" => "Đã xác nhận",
        "Active" or "InProgress" => "Đang thuê", "ReturnRequested" => "Yêu cầu trả xe",
        "Completed" => "Hoàn thành", "Cancelled" => "Đã hủy", "Rejected" => "Từ chối",
        _ => value
    };

    public static byte[] Render(string json, DateTime createdAt)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Invalid report snapshot.");
        var total = data.BookingsByStatus.Sum(x => x.Count);
        var max = data.RevenueByMonth.Select(x => Math.Abs(x.Revenue)).DefaultIfEmpty(0m).Max();
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(x => x.FontSize(10).FontColor("#172A37"));
                page.Header().Column(c =>
                {
                    c.Item().Text("RENTO").FontSize(24).Bold().FontColor("#087F9C");
                    c.Item().Text("BÁO CÁO VẬN HÀNH").FontSize(18).Bold();
                    c.Item().PaddingTop(5).Text($"Kỳ báo cáo: {data.From:dd/MM/yyyy} – {data.To:dd/MM/yyyy}");
                    c.Item().Text($"Ngày lập: {createdAt:dd/MM/yyyy} (UTC)");
                    c.Item().PaddingVertical(8).LineHorizontal(1).LineColor("#B8D5DE");
                });
                page.Content().PaddingVertical(10).Column(c =>
                {
                    c.Spacing(12);
                    c.Item().Background("#EAF5F7").Padding(12).Column(k =>
                    {
                        k.Item().Text("Tổng doanh thu").FontSize(11);
                        k.Item().Text(Money(data.TotalRevenue)).FontSize(23).Bold().FontColor("#087F9C");
                        k.Item().Text($"Tổng đơn: {total}   |   Hoàn thành: {data.BookingsByStatus.Where(x => x.Status == "Completed").Sum(x => x.Count)}");
                        k.Item().Text("Số liệu tại thời điểm lập báo cáo.").FontSize(9);
                    });
                    c.Item().Text("1. Doanh thu theo tháng").FontSize(13).Bold();
                    c.Item().Text("Tiền thuê khi giao xe; gia hạn và phụ phí khi hoàn tất trả xe. Không gồm cọc.").FontSize(9);
                    if (data.RevenueByMonth.Count == 0) c.Item().Text("Chưa có dữ liệu.");
                    foreach (var row in data.RevenueByMonth)
                    {
                        c.Item().Column(bar =>
                        {
                            bar.Item().Row(r =>
                            {
                                r.RelativeItem().Text(row.Month);
                                r.RelativeItem().AlignRight().Text(Money(row.Revenue));
                            });
                            var ratio = max > 0 ? (float)Math.Clamp(Math.Abs(row.Revenue) / max, 0m, 1m) : 0f;
                            bar.Item().PaddingTop(3).Row(r =>
                            {
                                if (ratio > 0) r.RelativeItem(ratio).Height(7).Background(row.Revenue < 0 ? "#E35C70" : "#0E9FBA");
                                if (ratio < 1) r.RelativeItem(1 - ratio).Height(7).Background("#E5EDF0");
                            });
                        });
                    }
                    c.Item().Text("2. Đơn thuê theo trạng thái").FontSize(13).Bold();
                    if (data.BookingsByStatus.Count == 0) c.Item().Text("Chưa có dữ liệu.");
                    foreach (var row in data.BookingsByStatus.OrderByDescending(x => x.Count))
                        c.Item().BorderBottom(1).BorderColor("#E5EDF0").PaddingBottom(4).Row(r =>
                        {
                            r.RelativeItem().Text(Status(row.Status));
                            r.ConstantItem(60).AlignRight().Text(row.Count.ToString());
                            r.ConstantItem(65).AlignRight().Text(total > 0 ? (row.Count / (decimal)total).ToString("P1", Vi) : "0%");
                        });
                    c.Item().Text("3. Top xe được thuê nhiều").FontSize(13).Bold();
                    if (data.TopCars.Count == 0) c.Item().Text("Chưa có dữ liệu.");
                    else c.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols => { cols.ConstantColumn(28); cols.RelativeColumn(3); cols.RelativeColumn(); cols.RelativeColumn(2); });
                        table.Header(h =>
                        {
                            foreach (var title in new[] { "STT", "Xe", "Số đơn", "Giá trị đơn" })
                                h.Cell().Background("#EAF5F7").Padding(5).Text(title).Bold();
                        });
                        for (var i = 0; i < data.TopCars.Count; i++)
                        {
                            var row = data.TopCars[i];
                            foreach (var value in new[] { (i + 1).ToString(), row.Name, row.Bookings.ToString(), Money(row.Amount) })
                                table.Cell().BorderBottom(1).BorderColor("#E5EDF0").Padding(5).Text(value);
                        }
                    });
                    c.Item().Text("Nguồn: bản báo cáo đã lưu trong hệ thống RENTO.").FontSize(9).FontColor("#526B78");
                });
                page.Footer().AlignRight().Text(t => { t.Span("Trang "); t.CurrentPageNumber(); t.Span(" / "); t.TotalPages(); });
            });
        }).GeneratePdf();
    }
}
