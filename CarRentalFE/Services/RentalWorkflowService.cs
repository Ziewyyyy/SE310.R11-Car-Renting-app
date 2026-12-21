using CarRentalFE.Models;

namespace CarRentalFE.Services;

public sealed class RentalWorkflowService(AuthService auth)
{
    public async Task<List<RentalExtensionItem>> GetExtensionsAsync(Guid? bookingId = null)
    {
        var client = await auth.GetAuthorizedClientAsync();
        var path = bookingId.HasValue ? $"rental-extensions/booking/{bookingId}" : "rental-extensions";
        return await client.GetFromJsonAsync<List<RentalExtensionItem>>(path) ?? [];
    }

    public Task<string?> CancelAsync(Guid bookingId) =>
        SendAsync(HttpMethod.Post, $"bookings/{bookingId}/cancel", new { });

    public Task<string?> ExtendAsync(Guid bookingId, DateTime newReturnDate) =>
        SendAsync(HttpMethod.Post, "rental-extensions", new { bookingId, newReturnDate });

    public Task<string?> ReviewExtensionAsync(Guid id, bool approve) =>
        SendAsync(HttpMethod.Patch, $"rental-extensions/{id}/review", new { approve });

    private async Task<string?> SendAsync(HttpMethod method, string path, object body)
    {
        var client = await auth.GetAuthorizedClientAsync();
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        using var response = await client.SendAsync(request);
        if (response.IsSuccessStatusCode) return null;
        try
        {
            return (await response.Content.ReadFromJsonAsync<ApiMessage>())?.Message ?? "Không thể thực hiện thao tác.";
        }
        catch (System.Text.Json.JsonException)
        {
            return "Không thể thực hiện thao tác.";
        }
    }

    private sealed record ApiMessage(string Message);
}
