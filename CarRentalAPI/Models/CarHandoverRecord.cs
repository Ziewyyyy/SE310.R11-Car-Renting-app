namespace CarRentalAPI.Models;

public class CarHandoverRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid? StaffId { get; set; }
    public string RecordType { get; set; } = "Pickup";
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
    public decimal LateFee { get; set; }
    public decimal DamageFee { get; set; }
    // Non-null denotes a new, locked return settlement; legacy records remain null.
    public string? ReturnCarStatus { get; set; }
    public decimal? SettlementRefundAmount { get; set; }
    public DateTime? SettlementCompletedAt { get; set; }
    public int Mileage { get; set; }
    public string ConditionNotes { get; set; } = "";
}
