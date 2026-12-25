namespace CarRentalAPI.Models;

public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid? ContractId { get; set; }
    public decimal Amount { get; set; }
    public DateTime? PaidAt { get; set; }
    // Legacy columns retained for historical VNPay payment rows; no active VNPay integration uses them.
    public DateTime? VnPayExpiresAt { get; set; }
    public string? VnPayCreatedDate { get; set; }
    public string? VnPayTransactionNo { get; set; }
    public string Method { get; set; } = "Cash";
    public string Status { get; set; } = "Pending";
    public string? TransactionCode { get; set; }
}
