namespace CarRentalAPI.Models;

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CustomerId { get; set; }
    public User Customer { get; set; } = null!;

    public Guid? AssignedStaffId { get; set; }

    public Guid CarId { get; set; }
    public Car Car { get; set; } = null!;

    public DateTime? PickupAppointmentAt { get; set; }
    public DateTime PickupDate { get; set; }
    public DateTime ReturnDate { get; set; }
    public DateTime? ActualReturnDate { get; set; }
    public DateTime? ReturnAppointmentAt { get; set; }

    public decimal TotalAmount { get; set; }

    // Null identifies older bookings whose first installment was already part of rent.
    public decimal? DepositAmount { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public decimal AmountDue => TotalAmount + (DepositAmount ?? 0m);

    public static decimal CalculateDeposit(decimal rentalAmount) =>
        Math.Round(rentalAmount * 0.2m / 1000m) * 1000m;

    public string Status { get; set; } = "Pending";

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;
}
