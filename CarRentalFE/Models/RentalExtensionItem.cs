namespace CarRentalFE.Models;

public sealed record RentalExtensionItem(Guid Id, Guid BookingId, DateTime NewReturnDate,
    decimal ExtraAmount, string Status, DateTime RequestedAt, DateTime? CurrentReturnDate = null,
    string? CustomerName = null, string? CarName = null)
{
    public string StatusLabel => Status switch
    {
        "Pending" => "Chờ duyệt",
        "Approved" => "Đã duyệt",
        "Rejected" => "Đã từ chối",
        _ => Status
    };
}
