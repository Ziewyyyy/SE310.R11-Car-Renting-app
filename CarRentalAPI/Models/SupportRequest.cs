namespace CarRentalAPI.Models;

public class SupportRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CustomerId { get; set; }

    public Guid? BookingId { get; set; }

    public Guid? StaffId { get; set; }

    public string Title { get; set; } = "";

    public string Category { get; set; } = "";

    public string Content { get; set; } = "";

    // Open | InProgress | Waiting | Resolved | Closed
    public string Status { get; set; } = "Open";

    // High | Medium | Low
    public string Priority { get; set; } = "Medium";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
