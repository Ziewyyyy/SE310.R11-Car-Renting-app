namespace CarRentalAPI.Dtos.Auth;

public sealed record LoginRequest(
    string Email,
    string Password);