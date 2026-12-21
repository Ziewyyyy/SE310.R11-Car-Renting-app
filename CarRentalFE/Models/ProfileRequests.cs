namespace CarRentalFE.Models.Auth;

public class UpdateProfileRequest
{
    public string? CitizenId { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? BirthDate { get; set; }   // dạng yyyy-MM-dd
    public string? Address { get; set; }
}

public class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public class ProfileResponse
{
    public bool HasCitizenId { get; set; }
    public Guid Id { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Role { get; set; } = "";
    public string? BirthDate { get; set; }   // dạng yyyy-MM-dd
    public string? Address { get; set; }
}
