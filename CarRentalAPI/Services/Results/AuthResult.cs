using CarRentalAPI.Dtos.Auth;

namespace CarRentalAPI.Services.Results;

public sealed record AuthResult(
    int StatusCode,
    string? Message = null,
    AuthResponse? Response = null);