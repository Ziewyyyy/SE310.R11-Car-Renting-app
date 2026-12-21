namespace CarRentalAPI.Models;

public sealed class HandoverPhoto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HandoverId { get; set; }
    public string Position { get; set; } = "";
    public string ContentType { get; set; } = "";
    public byte[] Content { get; set; } = [];
}
