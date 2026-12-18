using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Content;
using Shink.Mobile.Models;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class MobilePersonalPlaylistFeedTests
{
    [TestMethod]
    public async Task CompactFeedReturnsOnlyCoversAndOpeningOneReturnsItsOwnedOrderedTracks()
    {
        var publicCatalogueReads = 0;
        var id = Guid.NewGuid();
        var stories = Enumerable.Range(1, 100).Select(i =>
            new StoryItem($"story-{i}", $"Story {i}", "", $"/cover-{i}.png", "", AccessLevel: i == 1 ? "subscriber" : "free")).ToArray();
        SubscriberPlaylist[] saved = [new(id, "Reistyd", stories.Reverse().Select(s => s.Slug).ToArray()), new(Guid.NewGuid(), "Leeg", [])];
        await using var factory = new WebApplicationFactory<Shink.Components.App>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                foreach (var worker in services.Where(s => s.ServiceType == typeof(IHostedService)
                    && s.ImplementationType?.Assembly == typeof(Shink.Components.App).Assembly).ToArray())
                    services.Remove(worker);
                services.AddTransient<IStartupFilter, TestListener>();
                services.AddSingleton(Stub<IStoryCatalogService>((name, _) => name switch
                {
                    nameof(IStoryCatalogService.GetLuisterStoriesAsync) => Task.FromResult<IReadOnlyList<StoryItem>>(stories),
                    nameof(IStoryCatalogService.GetMyStoriesConfigurationAsync) => Task.FromResult<StoryPlaylist?>(new("my-stories", "My Stories", null, 1, [])),
                    nameof(IStoryCatalogService.GetLuisterPlaylistsAsync) => ReadPublicPlaylists(),
                    nameof(IStoryCatalogService.GetFreeStoriesAsync) => Task.FromResult<IReadOnlyList<StoryItem>>([]),
                    _ => throw new InvalidOperationException(name)
                }));
                services.AddSingleton(Stub<ISubscriptionLedgerService>((name, _) => name switch
                {
                    nameof(ISubscriptionLedgerService.HasActivePaidSubscriptionAsync) => Task.FromResult(false),
                    nameof(ISubscriptionLedgerService.GetActiveTierCodesAsync) => Task.FromResult<IReadOnlyList<string>>([]),
                    _ => throw new InvalidOperationException(name)
                }));
                services.AddSingleton(Stub<IStoryFavoriteService>((_, _) => Task.FromResult<IReadOnlyList<string>>(["story-100"])));
                services.AddSingleton(Stub<ISubscriberPlaylistService>((_, args) =>
                {
                    var owner = ((ClaimsPrincipal)args[2]!).FindFirst(ClaimTypes.Email)?.Value;
                    var selectedId = (Guid?)args[0];
                    return Task.FromResult(new SubscriberPlaylistListResult(true, owner == "listener@example.test"
                        ? saved.Where(p => selectedId == null || p.PlaylistId == selectedId).ToArray() : []));
                }));
            });
        });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Schink-Mobile-App", "1");
        client.DefaultRequestHeaders.Add("X-Test-Listener", "listener@example.test");
        var feed = await client.GetFromJsonAsync<Shink.Mobile.Models.MobileLuisterResponse>("/api/mobile/luister?compact=true");
        var cards = feed!.Sections!.Single(s => s.Kind == "my-stories").Playlists;
        Assert.HasCount(2, cards);
        Assert.AreEqual(id, cards[0].PersonalPlaylistId);
        Assert.AreEqual("Reistyd", cards[0].Title);
        StringAssert.EndsWith(cards[0].ArtworkUrl, "/cover-100.png");
        CollectionAssert.AreEqual(new[] { "cover-100.png", "cover-99.png", "cover-98.png", "cover-97.png" },
            cards[0].CoverUrls!.Select(url => new Uri(url).Segments.Last()).ToArray());
        Assert.IsEmpty(cards[1].CoverUrls!);
        Assert.IsTrue(cards.All(p => p.Stories.Count == 0 && p.ShowcaseStory is null));

        const string cardPath = "/api/mobile/luister?compact=true&personalOnly=true";
        var catalogueReadsBeforeRefresh = publicCatalogueReads;
        var refreshed = (await client.GetFromJsonAsync<SectionsResponse>(cardPath))!.Sections.Single();
        Assert.IsTrue(MobileLuisterSection.SamePersonalCards(feed.Sections!.Single(s => s.Kind == "my-stories"), refreshed));
        Assert.AreEqual(catalogueReadsBeforeRefresh, publicCatalogueReads);
        Assert.IsTrue(refreshed.Playlists.All(p => p.Stories.Count == 0 && p.ShowcaseStory is null));

        var path = $"/api/mobile/my-stories/playlists/{id:D}";
        var detail = (await client.GetFromJsonAsync<Detail>(path))!.Playlist!;
        CollectionAssert.AreEqual(saved[0].StorySlugs.ToArray(), detail.Stories.Select(s => s.Slug).ToArray());
        Assert.IsTrue(detail.Stories[0].IsFavorite);
        Assert.IsFalse(detail.Stories[0].IsLocked);
        Assert.IsTrue(detail.Stories[^1].IsLocked);
        var empty = await client.GetFromJsonAsync<Detail>($"/api/mobile/my-stories/playlists/{saved[1].PlaylistId:D}");
        Assert.AreEqual(saved[1].PlaylistId, empty!.Playlist!.PersonalPlaylistId);
        Assert.IsEmpty(empty.Playlist.Stories);
        client.DefaultRequestHeaders.Remove("X-Test-Listener");
        client.DefaultRequestHeaders.Add("X-Test-Listener", "other@example.test");
        Assert.IsNull((await client.GetFromJsonAsync<Detail>(path))!.Playlist);
        Assert.IsEmpty((await client.GetFromJsonAsync<SectionsResponse>(cardPath))!.Sections);

        Task<IReadOnlyList<StoryPlaylist>> ReadPublicPlaylists()
        {
            publicCatalogueReads++;
            return Task.FromResult<IReadOnlyList<StoryPlaylist>>([]);
        }
    }

    [TestMethod]
    public void UpdatingPersonalCardsKeepsOtherSectionsAndTheirVisitOrder()
    {
        var publicRow = PublicSection("stories", 10);
        var freeRow = PublicSection("gratis-stories", 20);
        var card = new MobilePlaylist("id", "Padstories", null, "/cover", "", [], PersonalPlaylistId: Guid.NewGuid());
        var personal = new MobileLuisterSection("my-stories", "My Stories", 0, null, [card]);
        var updated = MobileLuisterSection.WithPersonalSection([publicRow, freeRow], personal, paid: false, firstVisit: false);
        CollectionAssert.AreEqual(new[] { personal, freeRow, publicRow }, updated.ToArray());
        Assert.AreSame(publicRow, updated[2]);
        var firstVisit = MobileLuisterSection.WithPersonalSection(updated, personal, paid: false, firstVisit: true);
        Assert.AreSame(freeRow, firstVisit[0]);
        var removed = MobileLuisterSection.WithPersonalSection(updated, null, paid: true, firstVisit: false);
        CollectionAssert.AreEqual(new[] { publicRow, freeRow }, removed.ToArray());

        Assert.IsTrue(MobileLuisterSection.SamePersonalCards(personal, personal with { Playlists = [card with { }] }));
        Assert.IsFalse(MobileLuisterSection.SamePersonalCards(personal, personal with { Playlists = [card with { ArtworkUrl = "/new" }] }));
        Assert.IsFalse(MobileLuisterSection.SamePersonalCards(null, personal));

        static MobileLuisterSection PublicSection(string slug, int order) =>
            new("playlist", slug, order, new MobilePlaylist(slug, slug, null, "", "", []), []);
    }

    [TestMethod]
    public void CachedRowsCanOnlyBeReusedWithMatchingStoryAccessArtworkAndOrder()
    {
        var story = new Shink.Mobile.Models.MobileStorySummary("slug", "Title", "", "/image", "/thumb",
            "luister", false, false, "/detail", 30);
        var playlist = new MobilePlaylist("id", "Stories", null, "/cover", "", [story], CoverUrls: ["/cover"]);
        var row = new MobileLuisterSection("playlist", "Title", 1, playlist, []);
        var cards = new MobileLuisterSection("my-stories", "Personal", 2, null, [playlist]);
        var copy = playlist with { Stories = [story with { }], CoverUrls = ["/cover"] };
        Assert.IsTrue(MobileLuisterSection.SameFeed([row, cards],
            [row with { Playlist = copy }, cards with { Playlists = [copy] }]));
        Assert.IsFalse(MobileLuisterSection.SameFeed([row, cards], [cards, row]));
        Assert.IsFalse(MobileLuisterSection.SameFeed([row], [row with
            { Playlist = copy with { Stories = [story with { IsLocked = true }] } }]));
        Assert.IsFalse(MobileLuisterSection.SameFeed([cards], [cards with
            { Playlists = [copy with { CoverUrls = ["/changed"] }] }]));
        Assert.IsFalse(MobileLuisterSection.SameFeed([cards], []));
    }

    private sealed record SectionsResponse(IReadOnlyList<MobileLuisterSection> Sections);
    private sealed record Detail(MobilePlaylist? Playlist);

    private sealed class TestListener : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, run) =>
            {
                var email = context.Request.Headers["X-Test-Listener"].ToString();
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Email, email)], "Test"));
                return run(context);
            });
            next(app);
        };
    }

    private static T Stub<T>(Func<string, object?[], object?> respond) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Respond = respond;
        return proxy;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Respond { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Respond(method!.Name, args!);
    }
}
