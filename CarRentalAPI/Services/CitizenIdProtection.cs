using Microsoft.AspNetCore.DataProtection;

namespace CarRentalAPI.Services;

internal static class CitizenIdProtection
{
    internal static string Protect(IDataProtectionProvider provider, string value) =>
        provider.CreateProtector("RENTO.Customer.CitizenId.v1").Protect(value);

    internal static bool IsValid(string value) => value.Length == 12 && value.All(char.IsAsciiDigit);
}
