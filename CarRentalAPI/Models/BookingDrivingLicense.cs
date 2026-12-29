using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CarRentalAPI.Models;

// Private attachment: one immutable document per booking, not part of list responses.
public sealed class BookingDrivingLicense
{
    public const long MaxFileSize = 5 * 1024 * 1024;

    [Key]
    public Guid BookingId { get; set; }

    [MaxLength(100)]
    public string FileName { get; set; } = null!;

    [MaxLength(32)]
    public string ContentType { get; set; } = null!;

    [JsonIgnore]
    public byte[] Content { get; set; } = [];

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}
