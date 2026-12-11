namespace Shink.Components.Content;

public sealed record StoryPlaylist(
    string Slug,
    string Title,
    string? Description,
    int SortOrder,
    IReadOnlyList<StoryItem> Stories,
    bool ShowOnHome = false,
    string? LogoImagePath = null,
    string? BackdropImagePath = null,
    string? ShowcaseImagePath = null,
    string? AccentColorHex = null,
    string? AccentColorEndHex = null,
    string? FontColorHex = null,
    bool IncludeInSpeellysteCarousel = false,
    bool IsSystemPlaylist = false,
    string? SystemKey = null,
    string? ShowcaseStorySlug = null,
    bool ShowShowcaseImageOnLuisterPage = false)
{
    public const string DefaultLogoImagePath = "/branding/Storie_Hoekie_Logo_Banner.png";
    public const string DefaultBackdropImagePath = "/branding/Storie_Hoekie_Logo_Banner_Backdrop.png";

    public IReadOnlyList<LuisterFeaturedImage>? LuisterFeaturedImages { get; init; }
    public const string MyStoriesSystemKey = "my-stories";
    public IReadOnlyList<StoryPlaylist> PersonalPlaylists { get; init; } = [];
    public IReadOnlyList<string> CoverPaths { get; init; } = [];
    public Guid PlaylistId { get; init; }
    public IReadOnlyList<Guid>? SpeellysteCarouselOrder { get; init; }
    public IReadOnlySet<Guid>? SpeellysteSquarePlaylistIds { get; init; }
    public Guid? SpeellysteFeaturedPlaylistId { get; init; }

    public string ResolvedLogoImagePath => ResolveImagePath(LogoImagePath, DefaultLogoImagePath);

    public string ResolvedBackdropImagePath => ResolveImagePath(BackdropImagePath, DefaultBackdropImagePath);

    public string? ResolvedShowcaseImagePath => string.IsNullOrWhiteSpace(ShowcaseImagePath) ? null : ShowcaseImagePath.Trim();

    public StoryItem? ShowcaseStory =>
        string.IsNullOrWhiteSpace(ShowcaseStorySlug)
            ? null
            : Stories.FirstOrDefault(story =>
                string.Equals(story.Slug, ShowcaseStorySlug.Trim(), StringComparison.OrdinalIgnoreCase));

    public StoryItem? PreferredStory => ShowcaseStory ?? Stories.FirstOrDefault();

    private static string ResolveImagePath(string? candidate, string fallback) =>
        string.IsNullOrWhiteSpace(candidate) ? fallback : candidate.Trim();
}
