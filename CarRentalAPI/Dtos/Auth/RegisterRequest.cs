namespace CarRentalAPI.Dtos.Auth;

public sealed record RegisterRequest(
    string FullName,
    string Email,
    string Password,
    string? Phone,
    string? BirthDate = null,
    string? Address = null, string? CitizenId = null);