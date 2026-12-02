using Shink.Components.Content;

namespace Shink.Services;

public sealed partial class SupabaseAdminManagementService
{
    public async Task<AdminLuisterFeaturedImages?> GetLuisterFeaturedImagesAsync(
        string? adminEmail, CancellationToken cancellationToken = default)
    {
        if (!await TryResolveAdminContextAsync(adminEmail, cancellationToken) || !TryBuildSupabaseBaseUri(out var baseUri))
        {
            return null;
        }

        var uri = new Uri(baseUri, SpeellystePlaylistPath + "&select=updated_at,luister_featured_images");
        var rows = await FetchRowsAsync<AdminLuisterFeaturedImages>(uri, ResolveApiKey(), cancellationToken, throwOnFailure: true);
        return rows.SingleOrDefault();
    }

    public async Task<bool> SaveLuisterFeaturedImagesAsync(string? adminEmail, DateTimeOffset expectedUpdate,
        IReadOnlyList<LuisterFeaturedImage> images, CancellationToken cancellationToken = default)
    {
        if (!await TryResolveAdminContextAsync(adminEmail, cancellationToken) || !TryBuildSupabaseBaseUri(out var baseUri))
        {
            throw new UnauthorizedAccessException();
        }

        if (images.Any(image => image.Id == Guid.Empty || image.AfterPlaylistId == Guid.Empty ||
                string.IsNullOrWhiteSpace(image.ImagePath) || string.IsNullOrWhiteSpace(image.AltText)) ||
            images.DistinctBy(image => image.Id).Count() != images.Count)
        {
            throw new ArgumentException("Each featured image requires a unique ID, playlist, image and description.", nameof(images));
        }

        if (images.Any(image => !string.IsNullOrWhiteSpace(image.LinkUrl) && !LandingPageContentValidator.IsSafeLinkUrl(image.LinkUrl)))
        {
            throw new ArgumentException("A featured image has an invalid link.", nameof(images));
        }

        var revision = Uri.EscapeDataString(expectedUpdate.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        var uri = new Uri(baseUri, SpeellystePlaylistPath + $"&updated_at=eq.{revision}&select=playlist_id");
        using var request = CreateJsonRequest(HttpMethod.Patch, uri, ResolveApiKey(),
            new { luister_featured_images = images }, "return=representation");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (TryReadFirstGuidProperty(body, "playlist_id") is null)
        {
            // A lost response can leave the requested settings already saved.
            var current = await GetLuisterFeaturedImagesAsync(adminEmail, cancellationToken);
            if (current is null || !current.Images.SequenceEqual(images)) return false;
        }

        InvalidateStoryCatalogCache();
        return true;
    }
}
