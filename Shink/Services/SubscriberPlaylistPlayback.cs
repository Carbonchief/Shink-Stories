using System.Security.Claims;
using Shink.Components.Content;

namespace Shink.Services;

public static class SubscriberPlaylistPlayback
{
    public static async Task<StoryPlaylist?> LoadMyStoriesSectionAsync(IStoryCatalogService catalog,
        ISubscriberPlaylistService playlists, ClaimsPrincipal user, CancellationToken cancellationToken = default, bool coversOnly = false, bool requireSuccess = false)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var section = await catalog.GetMyStoriesConfigurationAsync(cancellationToken);
        if (section is null) return null;

        var result = await playlists.GetPlaylistsAsync(cancellationToken: cancellationToken, requestUser: user);
        if (!result.IsSuccess && requireSuccess) throw new InvalidOperationException(result.ErrorMessage);
        if (!result.IsSuccess || result.Playlists.Count == 0) return null;
        var bySlug = IndexStories(await catalog.GetLuisterStoriesAsync(cancellationToken));
        return section with { PersonalPlaylists = result.Playlists.Select(list => BuildPlaylist(list, bySlug, coversOnly)).ToArray() };
    }

    // Only current catalog metadata is used. Saved playlists contain slugs, never
    // audio locations; the player's existing access checks sign each playable item.
    public static StoryPlaylist BuildPlaylist(SubscriberPlaylist playlist, IReadOnlyList<StoryItem> catalog)
        => BuildPlaylist(playlist, IndexStories(catalog));

    private static Dictionary<string, StoryItem> IndexStories(IReadOnlyList<StoryItem> catalog) =>
        catalog.Where(SupabaseSubscriberPlaylistService.IsAudioStory)
            .DistinctBy(story => story.Slug, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(story => story.Slug, StringComparer.OrdinalIgnoreCase);

    private static StoryPlaylist BuildPlaylist(SubscriberPlaylist playlist, IReadOnlyDictionary<string, StoryItem> storiesBySlug, bool coverOnly = false)
    {
        var available = playlist.StorySlugs.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(slug => storiesBySlug.GetValueOrDefault(slug)).OfType<StoryItem>();
        var tracks = coverOnly ? available.Take(4).ToArray() : available.ToArray();
        var cover = coverOnly ? tracks.FirstOrDefault() : null;
        var artwork = string.IsNullOrWhiteSpace(cover?.ImagePath) ? cover?.ThumbnailPath : cover.ImagePath;
        return new StoryPlaylist(playlist.PlaylistId.ToString("D"), playlist.Title, null, 0,
            coverOnly ? [] : tracks, ShowcaseImagePath: artwork) {
                PlaylistId = playlist.PlaylistId,
                CoverPaths = tracks.Take(4).Select(story => string.IsNullOrWhiteSpace(story.ThumbnailFileName)
                    ? story.ImagePath : story.ThumbnailPath).ToArray()
            };
    }
}
