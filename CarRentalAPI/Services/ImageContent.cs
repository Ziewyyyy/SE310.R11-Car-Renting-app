namespace CarRentalAPI.Services;

internal static class ImageContent
{
    internal static string? Detect(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png" :
        bytes.StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" : null;
}
