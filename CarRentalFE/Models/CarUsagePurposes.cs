namespace CarRentalFE.Models;

public static class CarUsagePurposes
{
    public static readonly (string Code, string Label)[] Options =
    [
        ("city", "Đi trong thành phố"),
        ("family", "Du lịch gia đình"),
        ("business", "Đi công tác"),
        ("long_distance", "Đi đường dài"),
        ("outdoor", "Dã ngoại, địa hình"),
        ("group", "Di chuyển nhóm đông người"),
        ("event", "Dự tiệc, sự kiện")
    ];
    public static string Label(string code) => Options.FirstOrDefault(x => x.Code == code).Label ?? code;
}
