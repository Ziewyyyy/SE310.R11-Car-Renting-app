namespace CarRentalAPI.Dtos.Auth;

public sealed record ConfirmEmailRequest(
    string Email,
    string Token);