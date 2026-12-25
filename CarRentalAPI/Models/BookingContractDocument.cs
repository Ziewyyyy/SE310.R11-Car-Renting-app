using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CarRentalAPI.Models;

// One immutable draft and one signed upload per booking.
public sealed class BookingContractDocument
{
    [Key]
    public Guid BookingId { get; set; }
    public Guid ContractId { get; set; } = Guid.NewGuid();
    public DateTime ExportedAt { get; set; }
    public Guid ExportedBy { get; set; }
    [JsonIgnore] public byte[] Draft { get; set; } = [];
    [JsonIgnore] public byte[]? SignedPdf { get; set; }
    public DateTime? UploadedAt { get; set; }
    public Guid? UploadedBy { get; set; }
}
