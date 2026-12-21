using System.Net.Http.Json;
using CarRentalFE.Models.Reviews;

namespace CarRentalFE.Services;

public class ReviewApiService
{
    private readonly AuthService _auth;
    public ReviewApiService(AuthService auth) => _auth = auth;

    private async Task<HttpClient> ClientAsync() => await _auth.GetAuthorizedClientAsync();
    public async Task<List<EligibleReviewBooking>> EligibleAsync() =>
        await (await ClientAsync()).GetFromJsonAsync<List<EligibleReviewBooking>>("reviews/eligible") ?? new();
    public async Task<List<ReviewDto>> MineAsync() =>
        await (await ClientAsync()).GetFromJsonAsync<List<ReviewDto>>("reviews/mine") ?? new();
    public async Task<List<ReviewDto>> AdminAsync() =>
        await (await ClientAsync()).GetFromJsonAsync<List<ReviewDto>>("reviews/admin") ?? new();

    private static async Task EnsureAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync();
        throw new InvalidOperationException($"API {(int)response.StatusCode}: {body}");
    }
    public async Task CreateAsync(Guid bookingId, int rating, string content)
    {
        using var response = await (await ClientAsync()).PostAsJsonAsync("reviews", new { bookingId, rating, content });
        await EnsureAsync(response);
    }
    public async Task EditAsync(Guid id, int rating, string content)
    {
        using var response = await (await ClientAsync()).PutAsJsonAsync($"reviews/{id}", new { rating, content });
        await EnsureAsync(response);
    }

    public async Task DeleteAsync(Guid id)
    {
        using var response = await (await ClientAsync()).DeleteAsync($"reviews/{id}");
        await EnsureAsync(response);
    }

    public async Task ReplyAsync(Guid id, string content)
    {
        using var response = await (await ClientAsync()).PutAsJsonAsync($"reviews/{id}/reply", new { content });
        await EnsureAsync(response);
    }
    public async Task ChangeStatusAsync(Guid id, string status)
    {
        using var response = await (await ClientAsync()).PutAsJsonAsync($"reviews/{id}/status", new { status });
        await EnsureAsync(response);
    }
}
