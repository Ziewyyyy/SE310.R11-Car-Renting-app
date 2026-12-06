using System.Globalization;

namespace CarRentalFE.Components.Shared;

/// <summary>Hàm định dạng dùng chung cho các trang đặt xe / đơn thuê.</summary>
public static class BookingFormat
{
    private static readonly CultureInfo Vi = new("vi-VN");

    public static string Money(decimal value) => value.ToString("N0", Vi) + " ₫";

    public static string Date(DateTime value) => value.ToLocalTime().ToString("dd/MM/yyyy", Vi);

    public static string DateTimeText(DateTime value) =>
        value.ToLocalTime().ToString("dd/MM/yyyy · HH:mm", Vi);

    /// <summary>Mã hiển thị: #RT + ngày tạo + 4 ký tự cuối của Id, ví dụ #RT250622-0186.</summary>
    public static string Code(Guid id, DateTime createdAt) =>
        $"#RT{createdAt:yyMMdd}-{id.ToString("N")[^4..].ToUpperInvariant()}";

    public static string StatusText(string? status) => status switch
    {
        "Pending" => "Chờ xác nhận",
        "Confirmed" => "Đã xác nhận",
        "Active" or "InProgress" or "Rented" => "Đang thuê",
        "Completed" => "Hoàn thành",
        "Cancelled" or "Canceled" => "Đã hủy",
        _ => status ?? "Không xác định"
    };

    /// <summary>Tông màu badge: amber | green | cyan | red | gray.</summary>
    public static string StatusTone(string? status) => status switch
    {
        "Pending" => "amber",
        "Confirmed" => "cyan",
        "Active" or "InProgress" or "Rented" => "cyan",
        "Completed" => "green",
        "Cancelled" or "Canceled" => "red",
        _ => "gray"
    };

    /// <summary>Số bước đã hoàn thành trong timeline 5 bước (0..5).</summary>
    public static int TimelineStep(string? status) => status switch
    {
        "Pending" => 1,
        "Confirmed" => 3,
        "Active" or "InProgress" or "Rented" => 4,
        "Completed" => 5,
        _ => 1
    };

    public static int Days(DateTime pickup, DateTime ret) =>
        Math.Max(1, (int)Math.Ceiling((ret - pickup).TotalDays));

    public static string ImageUrl(string? path, string apiBase)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return path;
        return apiBase.TrimEnd('/') + "/" + path.TrimStart('/');
    }
}
