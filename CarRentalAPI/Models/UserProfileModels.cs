namespace CarRentalAPI.Models;

// BirthDate dạng "yyyy-MM-dd". Hai tham số mới có giá trị mặc định nên code cũ vẫn biên dịch được.
public sealed record UpdateUserProfileRequest(
    string FullName,
    string Email,
    string Phone,
    string? BirthDate = null,
    string? Address = null,
    string? CitizenId = null);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserProfileResponse(
    Guid Id,
    string FullName,
    string Email,
    string Phone,
    string Role,
    string? BirthDate = null,
    string? Address = null,
    bool HasCitizenId = false);

public sealed record UserProfileResult(
    int StatusCode,
    string? Message = null,
    UserProfileResponse? Profile = null,
    IReadOnlyList<UserProfileResponse>? Profiles = null);
