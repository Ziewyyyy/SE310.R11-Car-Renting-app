namespace CarRentalFE.Services;

public sealed class UserAvatarService(AuthService auth)
{
    private Guid? userId;
    private Task<string?>? currentImage;

    public event Action<string>? Changed;

    public async Task<string?> GetImageAsync()
    {
        var id = await auth.GetCurrentUserIdAsync();
        if (id != userId)
        {
            userId = id;
            currentImage = null;
        }

        if (id is null)
            return null;

        // Reuse the same request for the header and sidebar within this circuit.
        var request = currentImage ??= DownloadImageAsync();
        try
        {
            var image = await request;
            return currentImage == request ? image : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            if (currentImage == request)
                currentImage = null;
            return null;
        }
    }

    public async Task<bool> SaveImageAsync(byte[] bytes)
    {
        var id = await auth.GetCurrentUserIdAsync();
        if (id is null)
            return false;

        var client = await auth.GetAuthorizedClientAsync();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "image", "avatar");
        using var response = await client.PutAsync("users/me/avatar", form);
        if (!response.IsSuccessStatusCode)
            return false;

        var mediaType = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            ? "image/png" : "image/jpeg";
        var image = ToImageSource(mediaType, bytes);
        userId = id;
        currentImage = Task.FromResult<string?>(image);
        Changed?.Invoke(image);
        return true;
    }

    public async Task<string?> GetAuthorizedImageAsync(string path)
    {
        try { return await DownloadImageAsync(path); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        { return null; }
    }

    private Task<string?> DownloadImageAsync() => DownloadImageAsync("users/me/avatar");

    private async Task<string?> DownloadImageAsync(string path)
    {
        var client = await auth.GetAuthorizedClientAsync();
        using var response = await client.GetAsync(path);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        return mediaType is "image/png" or "image/jpeg"
            ? ToImageSource(mediaType, await response.Content.ReadAsByteArrayAsync())
            : null;
    }

    private static string ToImageSource(string mediaType, byte[] bytes) =>
        $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}";
}
