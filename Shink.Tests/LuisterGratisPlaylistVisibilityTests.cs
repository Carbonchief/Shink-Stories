using System.Reflection;
using System.Security.Claims;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Content;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class LuisterGratisPlaylistVisibilityTests
{
    private static readonly Guid GratisPlaylistId = new("c6eddbd6-e1e8-4a70-b996-b0344057a523");

    private static readonly Guid SpeellysteId = new("60e2618b-ced7-4187-850a-2b11fe67df55");

    public static IEnumerable<object[]> ActivePaidTiers =>
        new[] { StoryAccessPolicy.StoryCornerMonthlyTierCode }
            .Concat(StoryAccessPolicy.AllStoriesTierCodes)
            .Select(tier => new object[] { tier });

    [TestMethod]
    public void LuisterKeepsTheCatalogueInTheInitialHtml()
    {
        Assert.IsFalse(typeof(Luister).GetCustomAttribute<StreamRenderingAttribute>()?.Enabled ?? false);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task OnlyTheFirstRenderedCoverLoadsEagerly(bool firstGratisVisit, bool featureGratis)
    {
        var html = await RenderAsync(signedIn: true, activeTiers: ["gratis"],
            firstVisit: firstGratisVisit, featureGratis: featureGratis);
        using var document = new HtmlParser().ParseDocument(html);
        var covers = document.QuerySelectorAll("section.stories-carousel-section img");
        Assert.IsGreaterThan(1, covers.Length);
        Assert.AreEqual("eager", covers[0].GetAttribute("loading"));
        Assert.AreEqual("high", covers[0].GetAttribute("fetchpriority"));
        foreach (var cover in covers.Skip(1))
        {
            Assert.AreEqual("lazy", cover.GetAttribute("loading"));
            Assert.IsFalse(cover.HasAttribute("fetchpriority"));
        }
    }

    [TestMethod]
    [DynamicData(nameof(ActivePaidTiers))]
    public async Task Luister_ActivePaidTier_HidesGratisSectionAndCarouselEntry(string tier)
    {
        // A paid account may retain a gratis tier alongside its paid tier.
        var html = await RenderAsync(signedIn: true, activeTiers: ["gratis", tier]);
        using var document = new HtmlParser().ParseDocument(html);

        Assert.IsNull(document.QuerySelector("#luister-playlist-gratis-stories-heading"));
        Assert.IsNull(document.QuerySelector("a.luister-speellyste-link[href*='gratis-stories']"));
        Assert.IsNotNull(document.QuerySelector("#luister-playlist-slaaptyd-heading"));
        Assert.IsNotNull(document.QuerySelector("a[href='/luister/gratis-storie']"),
            "Free stories must remain available in other playlists for paying users.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Luister_NoActivePaidTier_KeepsConfiguredGratisPlaylist(bool signedIn, bool hasGratisTier)
    {
        // Lapsed subscribers have no active paid tier, even if they remain signed in.
        var html = await RenderAsync(signedIn, activeTiers: hasGratisTier ? ["gratis"] : []);
        using var document = new HtmlParser().ParseDocument(html);

        Assert.AreEqual("Gratis uit die admin", document.QuerySelector("#luister-playlist-gratis-stories-heading")?.TextContent.Trim());
        Assert.Contains("Die ingestelde beskrywing", html);
        Assert.IsNotNull(document.QuerySelector("a.luister-speellyste-link[href*='gratis-stories']"));
        Assert.IsNotNull(document.QuerySelector(".luister-gratis-stories-section a[href='/luister/gratis-storie']"));
    }

    [TestMethod]
    public async Task Luister_GratisOmittedByAdmin_DoesNotAddItForFreeUsers()
    {
        var html = await RenderAsync(signedIn: true, activeTiers: ["gratis"], includeGratis: false);
        using var document = new HtmlParser().ParseDocument(html);

        Assert.IsNull(document.QuerySelector("#luister-playlist-gratis-stories-heading"));
        Assert.IsNull(document.QuerySelector("a.luister-speellyste-link[href*='gratis-stories']"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Luister_FeaturedPlaylistFollowsCarouselVisibility(bool hasPaidAccess)
    {
        string[] activeTiers = hasPaidAccess ? [StoryAccessPolicy.StoryCornerMonthlyTierCode] : ["gratis"];
        var html = await RenderAsync(signedIn: true, activeTiers: activeTiers, featureGratis: true);
        using var document = new HtmlParser().ParseDocument(html);

        var featured = document.QuerySelector(".luister-speellyste-section > .luister-playlist-showcase");
        if (hasPaidAccess)
        {
            Assert.IsNull(featured);
            return;
        }

        Assert.IsNotNull(featured);
        var carousel = featured.NextElementSibling;
        Assert.IsNotNull(carousel);
        Assert.IsTrue(carousel.ClassList.Contains("stories-carousel-shell"));
        Assert.AreEqual(
            "/luister/speellys/gratis-stories/stories",
            featured.QuerySelector(".luister-playlist-showcase-link")?.GetAttribute("href"));
        Assert.AreEqual("/gratis-playlist.png", featured.QuerySelector(".luister-playlist-showcase-image")?.GetAttribute("src"));
        Assert.IsNotNull(carousel.QuerySelector("a.luister-speellyste-link[href*='gratis-stories']"));
    }

    [TestMethod]
    [DataRow(true, 2, 0)]
    [DataRow(false, 2, 1)]
    [DataRow(false, -1, 0)]
    public async Task GratisSectionFollowsVisitOrder(bool firstVisit, int adminSortOrder, int expectedSection)
    {
        var html = await RenderAsync(signedIn: true, activeTiers: ["gratis"], featureGratis: true,
            firstVisit: firstVisit, gratisSortOrder: adminSortOrder);
        using var document = new HtmlParser().ParseDocument(html);
        var sections = document.QuerySelectorAll("section.stories-carousel-section");
        Assert.IsTrue(sections[expectedSection].ClassList.Contains("luister-gratis-stories-section"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FeaturedImagesFollowTheirVisiblePlaylistIncludingTheSpeellysteSection(bool paid)
    {
        var images = new LuisterFeaturedImage[]
        {
            new(Guid.NewGuid(), GratisPlaylistId, "/first.png", "Eerste prent"),
            new(Guid.NewGuid(), SpeellysteId, "/carousel.png", "Besoek die winkel", "/winkel"),
            new(Guid.NewGuid(), GratisPlaylistId, "/second.png", "Tweede prent", "javascript:void(0)"),
            new(Guid.NewGuid(), Guid.NewGuid(), "/deleted.png", "Verwyderde speellys")
        };
        var html = await RenderAsync(true, paid ? [StoryAccessPolicy.StoryCornerMonthlyTierCode] : ["gratis"],
            firstVisit: true, featuredImages: images);
        using var document = new HtmlParser().ParseDocument(html);

        var link = document.QuerySelector(".luister-speellyste-section + a.luister-featured-link");
        Assert.AreEqual("/winkel", link?.GetAttribute("href"));
        var afterSpeellyste = link?.QuerySelector("img.luister-featured-image");
        Assert.AreEqual("Besoek die winkel", afterSpeellyste?.GetAttribute("alt"));
        Assert.AreEqual("/carousel.png", afterSpeellyste?.GetAttribute("src"));
        Assert.HasCount(paid ? 1 : 3, document.QuerySelectorAll("img.luister-featured-image"));
        if (!paid)
        {
            var first = document.QuerySelector(".luister-gratis-stories-section + img.luister-featured-image");
            Assert.AreEqual("Eerste prent", first?.GetAttribute("alt"));
            Assert.AreEqual("/second.png", first?.NextElementSibling?.GetAttribute("src"));
        }
    }

    [TestMethod]
    [DataRow(false, true, 2, 0)]
    [DataRow(true, false, 2, 0)]
    [DataRow(true, true, 0, 0)]
    [DataRow(true, true, 1, 1)]
    [DataRow(true, true, 2, 2)]
    public async Task MyStoriesShowsOnlyOwnedPlaylistCards(bool signedIn, bool enabled, int count, int expected)
    {
        var saved = new[] {
            new SubscriberPlaylist(Guid.NewGuid(), "Leë speellys", []),
            new SubscriberPlaylist(Guid.NewGuid(), "Padstories", ["gratis-storie"])
        }.Take(count).ToArray();
        var html = await RenderAsync(signedIn, [], myStoriesEnabled: enabled, savedPlaylists: saved);
        using var document = new HtmlParser().ParseDocument(html);
        var section = document.QuerySelector("section[aria-labelledby='luister-my-stories-heading']");
        if (expected == 0)
        {
            Assert.IsNull(section);
            Assert.DoesNotContain("Leë speellys", document.Body!.TextContent);
            return;
        }
        Assert.IsNotNull(section);
        var cards = section.QuerySelectorAll("a");
        Assert.HasCount(expected, cards);
        for (var i = 0; i < cards.Length; i++)
        {
            Assert.AreEqual($"/my-stories/speellys/{saved[i].PlaylistId:D}", cards[i].GetAttribute("href"));
            Assert.AreEqual(saved[i].Title, cards[i].QuerySelector("h3")!.TextContent);
        }
        Assert.IsNull(section.QuerySelector(".story-favorite-toggle"));
        Assert.IsNull(section.QuerySelector("a[href='/luister/gratis-storie']"));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    public async Task PersonalPlaylistCoverUsesFirstFourStoriesInSavedOrder(int count)
    {
        var stories = Enumerable.Range(1, count).Select(i =>
            new StoryItem($"story-{i}", $"Story {i}", "", $"/cover-{i}.png", "audio.mp3")).ToArray();
        var ordered = stories.Reverse().ToArray();
        SubscriberPlaylist[] saved = [new(Guid.NewGuid(), "Padstories", ordered.Select(s => s.Slug).ToArray())];
        var html = await RenderAsync(true, [], myStoriesEnabled: true, savedPlaylists: saved, catalogStories: stories);
        using var document = new HtmlParser().ParseDocument(html);
        var card = document.QuerySelector("section[aria-labelledby='luister-my-stories-heading'] .story-carousel-cover")!;
        Assert.AreEqual(count > 1, card.QuerySelector(".personal-playlist-grid") is not null);
        Assert.HasCount(count > 1 ? 4 : 0, card.QuerySelectorAll(".personal-playlist-tile"));
        var expected = count == 0 ? [StoryItem.PlaceholderImagePath] : ordered.Take(4).Select(s => s.ImagePath).ToArray();
        CollectionAssert.AreEqual(expected, card.QuerySelectorAll("img").Select(img => img.GetAttribute("src")).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConnectingLuisterReusesThePrerenderedPersonalSection(bool hasPlaylist)
    {
        var reads = 0;
        SubscriberPlaylist[] saved = hasPlaylist ? [new(Guid.NewGuid(), "My lys", [])] : [];
        var html = await RenderAsync(true, [], myStoriesEnabled: true, savedPlaylists: saved,
            reconnect: true, onPrivateRead: () => reads++);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(hasPlaylist, html.Contains("luister-my-stories-heading", StringComparison.Ordinal));
    }

    private static async Task<string> RenderAsync(bool signedIn, string[] activeTiers, bool includeGratis = true, bool featureGratis = false, bool firstVisit = false, int gratisSortOrder = 2, IReadOnlyList<LuisterFeaturedImage>? featuredImages = null,
        bool myStoriesEnabled = false, IReadOnlyList<SubscriberPlaylist>? savedPlaylists = null, bool reconnect = false, Action? onPrivateRead = null, IReadOnlyList<StoryItem>? catalogStories = null)
    {
        var freeStory = new StoryItem("gratis-storie", "Gratis storie", "", "/cover.png", "audio.mp3", AccessLevel: "free");
        var playlists = new List<StoryPlaylist>
        {
            new("slaaptyd", "Slaaptyd", null, 1, [freeStory], IncludeInSpeellysteCarousel: true)
        };
        if (includeGratis)
        {
            playlists.Add(new(StoryAccessPolicy.GratisPlaylistSlug, "Gratis uit die admin", "Die ingestelde beskrywing", gratisSortOrder,
                [freeStory], ShowcaseImagePath: "/gratis-playlist.png", IncludeInSpeellysteCarousel: true)
            {
                PlaylistId = GratisPlaylistId
            });
        }

        if (featureGratis || featuredImages is not null)
        {
            playlists.Add(new("speellyste", "Speellyste", null, 0, [], IsSystemPlaylist: true, SystemKey: "speellyste")
            {
                PlaylistId = SpeellysteId,
                LuisterFeaturedImages = featuredImages,
                SpeellysteFeaturedPlaylistId = featureGratis ? GratisPlaylistId : null
            });
        }

        using var services = new ServiceCollection()
            .AddLogging()
            .AddMemoryCache()
            .AddSingleton<NavigationManager, TestNavigationManager>()
            .AddSingleton<AuthenticationStateProvider>(new TestAuthenticationProvider(signedIn))
            .AddSingleton(Service<IStoryCatalogService>(method => method.Name switch
            {
                nameof(IStoryCatalogService.GetLuisterPlaylistsAsync) => Task.FromResult<IReadOnlyList<StoryPlaylist>>(playlists),
                nameof(IStoryCatalogService.GetMyStoriesConfigurationAsync) when signedIn => Task.FromResult<StoryPlaylist?>(
                    myStoriesEnabled ? new("my-stories", "My Stories", null, 4, [], IsSystemPlaylist: true, SystemKey: "my-stories") : null),
                nameof(IStoryCatalogService.GetLuisterStoriesAsync) => Task.FromResult(catalogStories ?? [freeStory]),
                _ => throw new InvalidOperationException("Unexpected catalog operation.")
            }))
            .AddSingleton(Service<ISubscriberPlaylistService>(method =>
            {
                if (!signedIn || !myStoriesEnabled || method.Name != nameof(ISubscriberPlaylistService.GetPlaylistsAsync))
                    throw new InvalidOperationException("Unexpected private playlist lookup.");
                onPrivateRead?.Invoke();
                return Task.FromResult(new SubscriberPlaylistListResult(true, savedPlaylists ?? []));
            }))
            .AddSingleton(Service<ISubscriptionLedgerService>(method => method.Name switch
            {
                nameof(ISubscriptionLedgerService.GetActiveTierCodesAsync) => Task.FromResult<IReadOnlyList<string>>(activeTiers),
                nameof(ISubscriptionLedgerService.RecordFirstLuisterVisitAsync) when signedIn => Task.FromResult(firstVisit),
                _ => throw new InvalidOperationException("Unexpected ledger operation.")
            }))
            .AddSingleton(Service<IStoryFavoriteService>(method => method.Name == nameof(IStoryFavoriteService.GetFavoriteStorySlugsAsync)
                ? Task.FromResult<IReadOnlyList<string>>([])
                : throw new InvalidOperationException("Rendering must not change favorites.")))
            .AddSingleton<IJSRuntime, NoRenderJs>()
            .BuildServiceProvider();
        await using var renderer = new TestRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var initial = await renderer.RenderPageAsync();
        if (!reconnect) return initial.Html;
        await using var interactive = new TestRenderer(services, services.GetRequiredService<ILoggerFactory>(), true);
        return (await interactive.RenderPageAsync(initial.Id)).Html;
    }

    private static T Service<T>(Func<MethodInfo, object?> handler) where T : class
    {
        var service = DispatchProxy.Create<T, TestService>();
        ((TestService)(object)service).Handler = handler;
        return service;
    }

    public class TestService : DispatchProxy
    {
        public Func<MethodInfo, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!);
    }

    private sealed class TestRenderer(IServiceProvider services, ILoggerFactory loggerFactory, bool interactive = false)
        : StaticHtmlRenderer(services, loggerFactory)
    {
        protected override RendererInfo RendererInfo { get; } = new(interactive ? "Server" : "Static", interactive);

        public Task<(Guid Id, string Html)> RenderPageAsync(Guid pageLoadId = default) => Dispatcher.InvokeAsync(async () =>
        {
            var page = (Luister)InstantiateComponent(typeof(Luister));
            page.PageLoadId = pageLoadId;
            var rendered = BeginRenderingComponent(page, ParameterView.Empty);
            await rendered.QuiescenceTask;
            return (page.PageLoadId, rendered.ToHtmlString());
        });

        protected override IComponent ResolveComponentForRenderMode(Type componentType, int? parentComponentId,
            IComponentActivator componentActivator, IComponentRenderMode renderMode) => componentActivator.CreateInstance(componentType);
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://schink.example/", "https://schink.example/luister");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Rendering should not navigate.");
    }

    private sealed class TestAuthenticationProvider(bool signedIn) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
            signedIn ? new ClaimsIdentity([new Claim(ClaimTypes.Email, "listener@example.com")], "test") : new ClaimsIdentity())));
    }

    private sealed class NoRenderJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new InvalidOperationException("Rendering must not use JavaScript.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
