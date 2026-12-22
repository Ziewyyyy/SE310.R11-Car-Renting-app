using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CarRentalAPI.Models;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Role { get; set; } = UserRoles.Customer; // Default role is Customer

    [Column(TypeName = "date")]
    public DateTime? DateOfBirth { get; set; }

    [MaxLength(255)]
    public string? Address { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? AvatarImage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AvatarContentType { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ProtectedCitizenId { get; set; }

    public bool IsDisabled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int SessionVersion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PasswordResetTokenHash { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? PasswordResetExpiresAt { get; set; }

    public bool EmailConfirmed { get; set; }
    public string? EmailConfirmationTokenHash { get; set; }
    public DateTime? EmailConfirmationExpiresAt { get; set; }
    // Legacy identifier retained for existing databases; never used for authentication.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? GoogleSubject { get; set; }

    public ICollection<Booking> Bookings { get; set; }
        = new List<Booking>();
}