namespace CarRentalAPI.Services;

/// <summary>Confirmation deadline measured from CreatedAt (UTC).</summary>
public sealed class PendingBookingExpiry
{
    public int Minutes { get; }

    public PendingBookingExpiry(int minutes)
    {
        if (minutes < 1 || minutes > 10080)
            throw new ArgumentOutOfRangeException(nameof(minutes), "BookingExpiry:PendingMinutes must be between 1 and 10080.");
        Minutes = minutes;
    }

    public DateTime Cutoff(DateTime nowUtc) => nowUtc.AddMinutes(-Minutes);
}
