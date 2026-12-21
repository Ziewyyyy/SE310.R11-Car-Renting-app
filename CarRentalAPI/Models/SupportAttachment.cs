namespace CarRentalAPI.Models;

public sealed class SupportAttachment
{
    public Guid SupportRequestId { get; set; }
    public string ContentType { get; set; } = "";
    public byte[] Image { get; set; } = [];
}
