using System.Security.Claims;
using CarRentalAPI.Models;

namespace CarRentalAPI.Controllers;

public static class Common
{
    // Npgsql (timestamptz) chỉ nhận DateTime kiểu UTC, hàm này đổi mọi giá trị về UTC
    public static DateTime Utc(DateTime d) =>
        d.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc)
            : d.ToUniversalTime();

    public static Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id) ? id : null;

    public static bool CanViewCustomer(ClaimsPrincipal user, Guid customerId) =>
        user.IsInRole(UserRoles.Admin) || user.IsInRole(UserRoles.Staff) || UserId(user) == customerId;
}
