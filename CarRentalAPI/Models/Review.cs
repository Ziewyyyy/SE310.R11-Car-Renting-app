namespace CarRentalAPI.Models;

public class Review
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid CarId { get; set; }
    public Guid? BookingId { get; set; }
    public int Rating { get; set; }
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Approved"; // Legacy storage: Pending and Approved are public; Hidden stays private.
    public string AdminReply { get; set; } = "";
    public DateTime? RepliedAt { get; set; }
}
