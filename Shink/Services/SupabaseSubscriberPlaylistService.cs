using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;
using Shink.Shared;

namespace Shink.Services;

public sealed class SupabaseSubscriberPlaylistService(
    HttpClient httpClient,
    IOptions<SupabaseOptions> options,
    AuthenticationStateProvider authenticationStateProvider,
    IStoryCatalogService storyCatalogService,
    ILogger<SupabaseSubscriberPlaylistService> logger) : ISubscriberPlaylistService
{
    public const int MaximumTitleLength = 80;
    public const int MaximumStories = 100;
    private const string UnavailableMessage = "Ons kon nie jou speellyste laai nie. Probeer asseblief weer.";

    public async Task<SubscriberPlaylistListResult> GetPlaylistsAsync(Guid? playlistId = null, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null)
    {
        var email = await GetSignedInEmailAsync(requestUser);
        if (email is null)
        {
            return new(false, [], "Teken in om jou speellyste te sien.");
        }

        var (json, _) = await CallRpcAsync("get_subscriber_playlists_versioned", new { p_email = email, p_playlist_id = playlistId }, cancellationToken);
        var playlists = ParsePlaylists(json);
        return playlists is null ? new(false, [], UnavailableMessage) : new(true, playlists);
    }

    public async Task<SubscriberPlaylistSaveResult> SavePlaylistAsync(Guid? playlistId, string title, IReadOnlyList<string> storySlugs, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null, string? expectedRevision = null)
    {
        var email = await GetSignedInEmailAsync(requestUser);
        if (email is null)
        {
            return new(false, ErrorMessage: "Teken in om jou speellys te stoor.");
        }

        var normalizedTitle = title.Trim();
        if (normalizedTitle.Length is 0 or > MaximumTitleLength)
        {
            return new(false, ErrorMessage: "Gee jou speellys 'n naam van 1 tot 80 karakters.");
        }

        var slugs = storySlugs.Select(slug => slug.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (slugs.Length > MaximumStories || slugs.Any(slug => slug.Length is 0 or > 160))
        {
            return new(false, ErrorMessage: "Kies hoogstens 100 stories vir jou speellys.");
        }

        var catalog = await storyCatalogService.GetLuisterStoriesAsync(cancellationToken);
        var availableSlugs = catalog.Where(IsAudioStory).Select(story => story.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (slugs.Any(slug => !availableSlugs.Contains(slug)))
        {
            return new(false, ErrorMessage: "Een van die stories is nie meer beskikbaar nie. Kies asseblief weer.");
        }

        if (playlistId.HasValue && string.IsNullOrWhiteSpace(expectedRevision))
            return new(false, ErrorMessage: "Werk die toepassing by en herlaai jou speellys voordat jy dit wysig.");

        var (json, error) = await CallRpcAsync("save_subscriber_playlist_versioned", new
        {
            p_email = email,
            p_playlist_id = playlistId,
            p_title = normalizedTitle,
            p_story_slugs = slugs,
            p_expected_revision = expectedRevision
        }, cancellationToken);
        return ParsePlaylists(json) is [var saved]
            ? new(true, saved)
            : new(false, ErrorMessage: error ?? "Ons kon nie jou speellys stoor nie. Probeer asseblief weer.");
    }

    public async Task<SubscriberPlaylistAppendResult> AppendStoryAsync(Guid playlistId, string storySlug, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null)
    {
        var email = await GetSignedInEmailAsync(requestUser);
        if (email is null) return new(false, ErrorMessage: "Teken in om stories by jou speellys te voeg.");

        var slug = storySlug.Trim().ToLowerInvariant();
        if (playlistId == Guid.Empty || slug.Length is 0 or > 160)
            return new(false, ErrorMessage: "Kies ’n geldige storie en speellys.");

        var catalog = await storyCatalogService.GetLuisterStoriesAsync(cancellationToken);
        if (!catalog.Any(story => IsAudioStory(story) && string.Equals(story.Slug, slug, StringComparison.OrdinalIgnoreCase)))
            return new(false, ErrorMessage: "Hierdie storie is nie meer beskikbaar vir speellyste nie.");

        var (json, _) = await CallRpcAsync("append_subscriber_playlist_story", new { p_email = email, p_playlist_id = playlistId, p_story_slug = slug }, cancellationToken);
        if (json is not null)
        {
            try
            {
                var result = JsonSerializer.Deserialize<AppendRow>(json, JsonSerializerOptions.Web);
                switch (result?.Status)
                {
                    case "added" or "already" when !string.IsNullOrWhiteSpace(result.Title):
                        return new(true, result.Title, result.Status == "already");
                    case "missing": return new(false, ErrorMessage: "Hierdie speellys is nie meer beskikbaar nie.");
                    case "full": return new(false, ErrorMessage: "Hierdie speellys het reeds 100 stories.");
                    case "unavailable": return new(false, ErrorMessage: "Hierdie storie is nie meer beskikbaar vir speellyste nie.");
                }
            }
            catch (JsonException) { }
        }
        return new(false, ErrorMessage: "Ons kon nie die storie byvoeg nie. Probeer asseblief weer.");
    }

    private sealed record AppendRow(string? Status, string? Title);

    public async Task<bool> DeletePlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default, ClaimsPrincipal? requestUser = null)
    {
        var email = await GetSignedInEmailAsync(requestUser);
        if (email is null || playlistId == Guid.Empty)
        {
            return false;
        }

        var (json, _) = await CallRpcAsync("delete_subscriber_playlist", new { p_email = email, p_playlist_id = playlistId }, cancellationToken);
        return string.Equals(json?.Trim(), "true", StringComparison.Ordinal);
    }

    public static bool IsAudioStory(Shink.Components.Content.StoryItem story) =>
        !string.Equals(story.StoryType, "video", StringComparison.OrdinalIgnoreCase);

    private async Task<string?> GetSignedInEmailAsync(ClaimsPrincipal? requestUser)
    {
        var user = requestUser ?? (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var email = user.FindFirst(ClaimTypes.Email)?.Value ?? user.Identity.Name;
        return string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
    }

    private async Task<(string? Json, string? Error)> CallRpcAsync(string functionName, object payload, CancellationToken cancellationToken)
    {
        var configuration = options.Value;
        if (string.IsNullOrWhiteSpace(configuration.SecretKey) || string.IsNullOrWhiteSpace(configuration.Url) ||
            !Uri.TryCreate(configuration.Url.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
        {
            return (null, null);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, $"rest/v1/rpc/{functionName}"))
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("apikey", configuration.SecretKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.SecretKey);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // Provider bodies may contain private playlist names; keep them out of logs.
                logger.LogWarning("Personal playlist operation {Function} failed. Status={Status}", functionName, (int)response.StatusCode);
                var error = functionName == "save_subscriber_playlist_versioned"
                    ? GetSaveError(response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken))
                    : null;
                return (null, error);
            }

            return (await response.Content.ReadAsStringAsync(cancellationToken), null);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            logger.LogWarning("Personal playlist operation {Function} could not reach Supabase.", functionName);
            return (null, null);
        }
    }

    private sealed record ProviderError(string? Code, string? Message);

    private static string? GetSaveError(HttpStatusCode status, string body)
    {
        try
        {
            return (status, JsonSerializer.Deserialize<ProviderError>(body, JsonSerializerOptions.Web)) switch
            {
                (HttpStatusCode.BadRequest, { Code: "22023", Message: "Playlist limit reached" }) => PersonalPlaylistLimits.LimitMessage,
                (HttpStatusCode.Conflict, { Code: "PT409" }) => "Jou speellys het intussen verander. Herlaai My Stories en maak die speellys weer oop.",
                (HttpStatusCode.NotFound, { Code: "PT404" }) => "Hierdie speellys is nie meer beskikbaar nie.",
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private static IReadOnlyList<SubscriberPlaylist>? ParsePlaylists(string? json)
    {
        if (json is null)
        {
            return null;
        }
        try
        {
            var rows = JsonSerializer.Deserialize<List<PlaylistRow>>(json);
            if (rows is null) return null;
            var playlists = new List<SubscriberPlaylist>(rows.Count);
            foreach (var row in rows)
            {
                if (row is null || row.PlaylistId == Guid.Empty || string.IsNullOrWhiteSpace(row.Title) ||
                    row.StorySlugs is null || row.StorySlugs.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(row.Revision))
                    return null;
                playlists.Add(new(row.PlaylistId, row.Title, row.StorySlugs, row.Revision));
            }
            return playlists;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class PlaylistRow
    {
        [JsonPropertyName("playlist_id")] public Guid PlaylistId { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
        [JsonPropertyName("revision")] public string? Revision { get; set; }
        [JsonPropertyName("story_slugs")] public string[]? StorySlugs { get; set; }
    }
}
