namespace CarRentalFE.Models.Auth;

public class RegisterRequest
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? BirthDate { get; set; }
    public string? CitizenId { get; set; }
    public string? Address { get; set; }
    public string Password { get; set; } = "";
}