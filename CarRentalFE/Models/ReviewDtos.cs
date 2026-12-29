namespace CarRentalFE.Models.Reviews;

public class EligibleReviewBooking
{
    public Guid Id { get; set; }
    public Guid CarId { get; set; }
    public string CarName { get; set; } = "";
    public DateTime CompletedAt { get; set; }
}

public class ReviewDto
{
    public Guid Id { get; set; }
    public Guid? BookingId { get; set; }
    public Guid CarId { get; set; }
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public string CarName { get; set; } = "";
    public string LicensePlate { get; set; } = "";
    public int Rating { get; set; }
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; } = "Approved";
    public string AdminReply { get; set; } = "";
    public DateTime? RepliedAt { get; set; }
}
