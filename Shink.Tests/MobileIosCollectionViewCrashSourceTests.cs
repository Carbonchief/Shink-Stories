using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shink.Tests;

[TestClass]
public sealed class MobileIosCollectionViewCrashSourceTests
{
    [TestMethod]
    public void IosCollectionViewsDisableOffscreenCellPrefetch()
    {
        var mauiProgram = File.ReadAllText(GetRepoPath("Shink.Mobile", "MauiProgram.cs"));
        var project = File.ReadAllText(GetRepoPath("Shink.Mobile", "Shink.Mobile.csproj"));

        StringAssert.Contains(project, "<MauiVersion>10.0.130</MauiVersion>");
        Assert.IsFalse(mauiProgram.Contains("UIKit.UIUserInterfaceIdiom.Pad", StringComparison.Ordinal),
            "The stable handler must also cover the iPhone TemplatedCell2 crash.");
        StringAssert.Contains(
            mauiProgram,
            "Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler>();");
        StringAssert.Contains(mauiProgram, "ConfigureCollectionViewStability();");
        StringAssert.Contains(mauiProgram, "ViewHandler.ViewMapper.AppendToMapping(");
        StringAssert.Contains(mauiProgram, "view is CollectionView");
        StringAssert.Contains(mauiProgram, "handler.PlatformView is UIKit.UICollectionView collectionView");
        StringAssert.Contains(mauiProgram, "collectionView.PrefetchingEnabled = false;");
    }

    [TestMethod]
    public void IpadCollectionHandlerKeepsTheFullVisualTreatment()
    {
        var liquidGlass = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "MobileLiquidGlass.cs"));
        var luisterPage = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "LuisterPage.cs"));
        var progressiveImage = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "ProgressiveCachedImage.cs"));

        StringAssert.Contains(
            liquidGlass,
            "UIBlurEffect.FromStyle(");
        StringAssert.Contains(liquidGlass, "new UIVisualEffectView(materialEffect)");
        Assert.IsFalse(liquidGlass.Contains("SetIpadScrollActive", StringComparison.Ordinal));
        StringAssert.Contains(luisterPage, "IsAndroid\n            ? null!");
        StringAssert.Contains(progressiveImage, "FadeToAsync(1, FadeInDurationMilliseconds, Easing.CubicOut)");
    }

    [TestMethod]
    public void IosLuisterFeedUsesVirtualizedCollectionView()
    {
        var luisterPage = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "LuisterPage.cs"));

        StringAssert.Contains(
            luisterPage,
            "private static bool UsesCollectionViewFeed => IsAndroid || IsIOS;");
        StringAssert.Contains(luisterPage, "ItemTemplate = new LuisterFeedTemplateSelector(this)");
        StringAssert.Contains(luisterPage, "_feedView.Loaded += OnFeedFirstLoaded;");
        StringAssert.Contains(luisterPage, "_feedView!.Loaded -= OnFeedFirstLoaded;");
        StringAssert.Contains(luisterPage, "-collection.AdjustedContentInset.Top");
        StringAssert.Contains(luisterPage, "ReplaceFeedItems(nextItems);");
    }

    [TestMethod]
    public void IosLuisterKeepsBoundedReusePoolsIndependentOfTheResumeCard()
    {
        var source = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "LuisterPage.cs"));
        StringAssert.Contains(source, "ShouldShowPlaylistShowcase(section.Playlist) ? featured++ : compact++");
        StringAssert.Contains(source, "LuisterFeedItem.PlaylistShowcase(section, groups++)");
        StringAssert.Contains(source, "templates[Math.Min(index, templates.Length - 1)]");
        var selector = source[source.IndexOf("protected override DataTemplate OnSelectTemplate", StringComparison.Ordinal)..
            source.IndexOf("private sealed class ReusablePlaylistSectionView", StringComparison.Ordinal)];
        StringAssert.Contains(selector, "SelectRow(_groups, group.IndexWithinShape)");
        StringAssert.Contains(selector, "row.IndexWithinShape");
        Assert.IsFalse(selector.Contains("new DataTemplate", StringComparison.Ordinal),
            "Selecting a cell must reuse the existing template identity.");
    }

    [TestMethod]
    public void IosLuisterPlaylistRowsReuseControlsAndDisplaySizedArtwork()
    {
        var luisterPage = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "LuisterPage.cs"));
        var apiClient = File.ReadAllText(GetRepoPath("Shink.Mobile", "Services", "MobileApiClient.cs"));
        var optimizer = File.ReadAllText(GetRepoPath(
            "Shink.Mobile",
            "Platforms",
            "iOS",
            "IosImageCacheOptimizer.cs"));

        StringAssert.Contains(luisterPage, "new ReusablePlaylistSectionView(owner)");
        StringAssert.Contains(luisterPage, "new ReusableStoryCarouselCardView(owner)");
        StringAssert.Contains(
            luisterPage,
            "if (!ReferenceEquals(_playlist, playlist) || Math.Abs(_lastWidth - _owner.Width) >= 1)");
        StringAssert.Contains(luisterPage, "if (!string.Equals(_imageKey, imageKey, StringComparison.Ordinal))");
        StringAssert.Contains(luisterPage, "PageHelpers.BuildStoryImageRequest(");
        StringAssert.Contains(luisterPage, "AutomationId = \"favorite-carousel-story\"");
        StringAssert.Contains(luisterPage, "_story = _owner.ResolveCurrentFavoriteState(item.Story);");
        StringAssert.Contains(luisterPage, "ApplyFavoriteOverlayState(_favoriteButton, _story, updateAutomationId: false)");
        StringAssert.Contains(luisterPage, "_image.WidthRequest = coverWidth;");
        StringAssert.Contains(luisterPage, "_image.HeightRequest = coverHeight;");
        StringAssert.Contains(luisterPage, "_artwork.WidthRequest = cardWidth;");
        StringAssert.Contains(luisterPage, "_artwork.HeightRequest = coverHeight;");
        StringAssert.Contains(luisterPage, "HorizontalOptions = LayoutOptions.Fill,");
        StringAssert.Contains(luisterPage, "VerticalOptions = LayoutOptions.Fill,");
        StringAssert.Contains(luisterPage, "maxDegreeOfParallelism: IsAndroid || IsIOS ? 1 : 4");
        StringAssert.Contains(apiClient, "IosImageCacheOptimizer.TryResolveDisplayPath(cachedPath, out cachedPath)");
        StringAssert.Contains(apiClient, "IosImageCacheOptimizer.EnsureOptimized(cachePath, cancellationToken)");
        StringAssert.Contains(optimizer, "ResolveMaxPixelDimension()");
        StringAssert.Contains(optimizer, "PhoneMaxPixelDimension = 1280");
        StringAssert.Contains(optimizer, "TabletMaxPixelDimension = 1280");
        StringAssert.Contains(optimizer, "CreateThumbnailFromImageAlways = true");
        StringAssert.Contains(optimizer, "MaxPixelSize = maxPixelDimension");
    }

    [TestMethod]
    public void IosTabletFeedAvoidsOversizedDecodes()
    {
        var optimizer = File.ReadAllText(GetRepoPath(
            "Shink.Mobile",
            "Platforms",
            "iOS",
            "IosImageCacheOptimizer.cs"));
        StringAssert.Contains(optimizer, "TabletMaxPixelDimension = 1280");
    }

    [TestMethod]
    public void IosFeedBoundsDecodeWorkAndSizesCardsBeforeRequestingArtwork()
    {
        var service = File.ReadAllText(GetRepoPath("Shink.Mobile", "Platforms", "iOS", "IpadStoryImageSource.cs"));
        var image = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "ProgressiveCachedImage.cs"));
        var feed = File.ReadAllText(GetRepoPath("Shink.Mobile", "Pages", "LuisterPage.cs"));
        StringAssert.Contains(service, "DecodeSlots.WaitAsync(cancellationToken)");
        StringAssert.Contains(service, "Task.Run(() => Load(");
        StringAssert.Contains(service, "DecodeSlots.Release();");
        StringAssert.Contains(image, "if (PrepareForScrolling &&");
        Assert.IsFalse(image.Contains("DeviceIdiom.Tablet", StringComparison.Ordinal));
        var card = feed.IndexOf("private sealed class ReusableStoryCarouselCardView", StringComparison.Ordinal);
        var size = feed.IndexOf("_artwork.HeightRequest = coverHeight;", card, StringComparison.Ordinal);
        var request = feed.IndexOf("_artwork.Request = PageHelpers.BuildStoryCardImageRequest(", card, StringComparison.Ordinal);
        Assert.IsTrue(card >= 0 && size > card && request > size);
    }

    private static string GetRepoPath(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine([current.FullName, .. relativeSegments]);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Could not locate repository file: {Path.Combine(relativeSegments)}");
    }
}
