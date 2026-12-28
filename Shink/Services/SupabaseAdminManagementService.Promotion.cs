using System.Net;
using Microsoft.Extensions.Caching.Memory;

namespace Shink.Services;

public sealed partial class SupabaseAdminManagementService
{
    private const string PromotionKey = "website_promotion";
    private const string PromotionQuery = "rest/v1/site_settings?select=setting_value,updated_at";

    private async Task<PromotionSettings> ReadPromotionAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken)
    {
        var uri = new Uri(baseUri, $"{PromotionQuery}&setting_key=eq.{PromotionKey}");
        var rows = await FetchRowsAsync<PromotionSettings>(uri, apiKey, cancellationToken, throwOnFailure: true);
        return rows.SingleOrDefault() ?? new PromotionSettings(WebsitePromotion.Empty, null);
    }

    public async Task<PromotionSettings> GetPromotionSettingsAsync(string? adminEmail, CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        return await ReadPromotionAsync(context.BaseUri, context.ApiKey, cancellationToken);
    }

    public async Task<PromotionSettings?> SavePromotionAsync(string? adminEmail, WebsitePromotion promotion,
        DateTimeOffset? expectedUpdate, CancellationToken cancellationToken = default)
    {
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        if (!promotion.IsValid() || promotion.StatusAt(DateTimeOffset.UtcNow) == PromotionStatus.Ended)
            throw new ArgumentException("Invalid website promotion.", nameof(promotion));

        var path = PromotionQuery;
        if (expectedUpdate is { } revision)
            path += $"&setting_key=eq.{PromotionKey}&updated_at=eq.{Uri.EscapeDataString(revision.ToString("O"))}";
        using var request = CreateJsonRequest(expectedUpdate.HasValue ? HttpMethod.Patch : HttpMethod.Post,
            new Uri(context.BaseUri, path), context.ApiKey,
            new { setting_key = PromotionKey, setting_value = promotion }, "return=representation");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict) return null;
        response.EnsureSuccessStatusCode();
        _memoryCache.Remove(PromotionKey);
        var saved = await response.Content.ReadFromJsonAsync<PromotionSettings[]>(JsonOptions, cancellationToken);
        return saved?.SingleOrDefault();
    }

    public async Task<WebsitePromotion?> GetActivePromotionAsync(string page, CancellationToken cancellationToken = default)
    {
        if (page is not ("home" or "luister" or "winkel")) return null;
        if (!TryBuildSupabaseBaseUri(out var baseUri) || string.IsNullOrWhiteSpace(ResolveApiKey())) return null;
        var value = await _memoryCache.GetOrCreateAsync(PromotionKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            try
            {
                return (await ReadPromotionAsync(baseUri, ResolveApiKey(), cancellationToken)).Promotion;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Skipping unavailable website promotion.");
                return null;
            }
        });
        // Cache only the settings. Check the schedule on every visit, even during a cache hit.
        return value?.ShowsOn(page) == true ? value : null;
    }
}
