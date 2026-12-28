using System.Net;
using System.Reflection;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shink.Components.Content;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    public async Task StoryExtras_SaveReloadAndClearLinks_PreserveStoryData()
    {
        const string email = "admin@example.com";
        var story = Guid.NewGuid();
        var document = Guid.NewGuid();
        var product = Guid.NewGuid();
        var metadata = JsonSerializer.SerializeToElement(new { source = "original" });
        var handler = new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{ "email": "admin@example.com" }]""");
            if (IsSupabaseGet(request, "/rest/v1/stories"))
                return JsonResponse(JsonSerializer.Serialize(new[] { new { story_id = story, slug = "test", title = "Test", metadata } }));
            if (request.Method == HttpMethod.Patch && request.RequestUri?.AbsolutePath == "/rest/v1/stories")
            {
                metadata = JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
                    .GetProperty("metadata");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var service = CreateService(handler);
        var details = AdminStorySummaryDetails.Empty with
        {
            Lessons = ["Deel met ander"],
            Extras = new([document, Guid.Empty, document], [product])
        };
        var request = new AdminStoryUpdateRequest(story, "test", "Test", null, null, null, [], null, null,
            "local", null, null, null, "story", "free", "draft", 0, null, null, details);
        var saved = await service.UpdateStoryAsync(email, request);
        Assert.IsTrue(saved.IsSuccess, saved.ErrorMessage);
        var loaded = (await service.GetStoriesAsync(email)).Single().SummaryDetails!;
        Assert.AreEqual(document, loaded.Extras!.DocumentIds.Single());
        Assert.AreEqual(product, loaded.Extras.ProductIds.Single());
        var cleared = await service.UpdateStoryAsync(email, request with
        {
            SummaryDetails = loaded with { Extras = StoryExtraLinks.Empty }
        });
        Assert.IsTrue(cleared.IsSuccess, cleared.ErrorMessage);
        var after = (await service.GetStoriesAsync(email)).Single().SummaryDetails!;
        Assert.IsNull(after.Extras);
        Assert.AreEqual("Deel met ander", after.Lessons.Single());
        Assert.AreEqual("original", metadata.GetProperty("source").GetString());
    }
}

[TestClass]
public sealed class StoryExtrasTests
{
    private static readonly Guid Download = Guid.NewGuid();
    private static readonly Guid Premium = Guid.NewGuid();
    private static readonly Guid Product = Guid.NewGuid();
    private static readonly Guid Disabled = Guid.NewGuid();

    [TestMethod]
    public async Task SuggestionsPutTitleMatchesFirstWithoutLinkingOrHidingOtherChoices()
    {
        var html = await RenderComponentAsync<AdminStoryExtras>(new()
        {
            [nameof(AdminStoryExtras.Links)] = StoryExtraLinks.Empty,
            [nameof(AdminStoryExtras.StoryTitle)] = "Suurlemoentjie",
            [nameof(AdminStoryExtras.LanguageCode)] = "en",
            [nameof(AdminStoryExtras.InStoryTab)] = true
        });
        var dom = new HtmlParser().ParseDocument(html);
        Assert.AreEqual("Suggested for this story", dom.QuerySelector(".suggested")!.TextContent.Trim());
        var choices = dom.QuerySelectorAll(".choice");
        Assert.AreEqual(4, choices.Length);
        Assert.Contains("Suurlemoentjie", choices[0].TextContent);
        Assert.IsNull(dom.QuerySelector("input:checked"));
        Assert.IsNull(dom.QuerySelector("section[aria-label=Ekstras]"));
    }

    [TestMethod]
    public void SuggestionsIgnoreGenericWordsAndCategoryButUseFilenames()
    {
        var story = StoryExtraSearch.StoryTerms("Die Wâre Wenner");
        var related = new StoryExtraSearch("Kleur in", "die-ware_wenner-01.pdf", "PDF");
        var unrelated = new StoryExtraSearch("Die ander storie", "blad.pdf", "Ware Wenner");
        Assert.IsTrue(related.Relevance(story) > 0);
        Assert.AreEqual(0, unrelated.Relevance(story));
        Assert.AreEqual(0, related.Relevance(StoryExtraSearch.StoryTerms("Die storie van")));
        Assert.AreEqual(0, related.Relevance(StoryExtraSearch.StoryTerms(null)));
    }

    [TestMethod]
    public void SearchMatchesWordsAcrossFieldsAndPrioritizesTheName()
    {
        var match = new StoryExtraSearch("Die Ware Wenner", "kaart-01.pdf", "Storiekaarte");
        var category = new StoryExtraSearch("Inkleur", "blad.pdf", "Die Ware Wenner");
        var terms = StoryExtraSearch.Words("DIE wáre-wenner");
        Assert.IsTrue(match.SearchRank(terms) > category.SearchRank(terms));
        Assert.IsTrue(match.SearchRank(StoryExtraSearch.Words("01.PDF   wenner STORIE")) > 0);
        Assert.AreEqual(-1, match.SearchRank(StoryExtraSearch.Words("wenner winkel")));
    }

    [TestMethod]
    public async Task OnlyLinkedAndAvailableItemsHaveCards()
    {
        var html = await RenderAsync(new([Download, Premium], [Product, Disabled, Guid.NewGuid()]));
        var dom = new HtmlParser().ParseDocument(html);
        Assert.AreEqual(2, dom.QuerySelectorAll("a").Length);
        Assert.AreEqual($"/media/resources/{Download}", dom.QuerySelector("a[download]")!.GetAttribute("href"));
        Assert.IsNotNull(dom.QuerySelector("a[href='/winkel/produk/suurlemoentjie'][target='_blank']"));
        Assert.DoesNotContain(Premium.ToString(), html);
        Assert.Contains("PDF · 90 B", dom.Body!.TextContent);
        Assert.Contains(StoreCheckoutRules.FormatZar(StoreProductCatalog.All[0].UnitPriceZar), dom.Body.TextContent);
    }

    [TestMethod]
    public async Task UnavailableLinksAndMissingAccountsHaveNoHeadingOrPreview()
    {
        Assert.IsTrue(string.IsNullOrWhiteSpace(await RenderAsync(new([Premium, Guid.NewGuid()], [Disabled]))));
        Assert.IsTrue(string.IsNullOrWhiteSpace(await RenderAsync(new([Download], [Product]), email: "")));
        Assert.IsTrue(string.IsNullOrWhiteSpace(await RenderAsync(StoryExtraLinks.Empty)));
    }

    [TestMethod]
    public async Task AnnualSubscriptionCanUseMonthlyAllStoriesDownload()
    {
        var html = await RenderAsync(new([Premium], []), [StoryAccessPolicy.AllStoriesYearlyTierCode]);
        Assert.Contains($"/media/resources/{Premium}/preview", html);
        Assert.Contains("Laai af", html);
        Assert.DoesNotContain("/winkel/", html);
    }

    [TestMethod]
    [DataRow("en", "Listener preview", "Plan required", "Unavailable product")]
    [DataRow("af", "Luisteraarvoorskou", "Plan vereis", "Produk nie beskikbaar nie")]
    public async Task EditorShowsLinkedItemsAndUnavailableReferencesWithoutActiveLinks(
        string language, string heading, string restriction, string unavailable)
    {
        var html = await RenderComponentAsync<AdminStoryExtras>(new()
        {
            [nameof(AdminStoryExtras.Links)] = new StoryExtraLinks([Premium], [Product, Disabled]),
            [nameof(AdminStoryExtras.StoryTitle)] = "Storie & maatjies",
            [nameof(AdminStoryExtras.LanguageCode)] = language
        });
        var dom = new HtmlParser().ParseDocument(html);
        Assert.Contains(heading, dom.Body!.TextContent);
        Assert.Contains(restriction, dom.Body.TextContent);
        Assert.Contains(unavailable, dom.Body.TextContent);
        Assert.Contains("Storie & maatjies", dom.Body.TextContent);
        Assert.AreEqual(3, dom.QuerySelectorAll("input[type=checkbox][checked]").Length);
        Assert.AreEqual(2, dom.QuerySelectorAll("section[aria-label=Ekstras] .extra").Length);
        Assert.AreEqual(0, dom.QuerySelectorAll("a[href], [download]").Length);
        Assert.AreEqual(4, dom.QuerySelectorAll("button[aria-pressed]").Length);
    }

    [TestMethod]
    public async Task EditorExplainsEmptyPreviewAndDisablesChangesWhileSaving()
    {
        var html = await RenderComponentAsync<AdminStoryExtras>(new()
        {
            [nameof(AdminStoryExtras.Links)] = StoryExtraLinks.Empty,
            [nameof(AdminStoryExtras.LanguageCode)] = "en",
            [nameof(AdminStoryExtras.Disabled)] = true
        });
        var dom = new HtmlParser().ParseDocument(html);
        Assert.Contains("No visible extras", dom.Body!.TextContent);
        Assert.IsNull(dom.QuerySelector("section[aria-label=Ekstras]"));
        Assert.IsNotNull(dom.QuerySelector("input[type=checkbox][disabled]"));
        Assert.IsNull(dom.QuerySelector("input[type=checkbox]:not([disabled])"));
    }

    private static Task<string> RenderAsync(StoryExtraLinks links, string[]? tiers = null, string email = "reader@example.test") =>
        RenderComponentAsync<StoryExtras>(new()
        {
            [nameof(StoryExtras.Links)] = links,
            [nameof(StoryExtras.Email)] = email
        }, tiers);

    private static async Task<string> RenderComponentAsync<T>(Dictionary<string, object?> parameters, string[]? tiers = null)
        where T : IComponent
    {
        var ledger = DispatchProxy.Create<ISubscriptionLedgerService, CatalogProxy>();
        ((CatalogProxy)ledger).Tiers = tiers ?? [];
        using var services = new ServiceCollection().AddLogging().AddSingleton(ledger)
            .AddSingleton(DispatchProxy.Create<IResourceCatalogService, CatalogProxy>())
            .AddSingleton(DispatchProxy.Create<IStoreProductCatalogService, CatalogProxy>()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    public class CatalogProxy : DispatchProxy
    {
        public IReadOnlyList<string> Tiers { get; set; } = [];

        private static ResourceDocumentItem Document(Guid id, string? tier = null) =>
            new(id, "kaart.pdf", "Storiekaart", $"/media/resources/{id}", $"/media/resources/{id}/preview", tier, 90, DateTimeOffset.UtcNow);

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(ISubscriptionLedgerService.GetActiveTierCodesAsync) => Task.FromResult(Tiers),
            nameof(IResourceCatalogService.GetResourceTypesAsync) => Task.FromResult<IReadOnlyList<ResourceTypeCatalog>>(
                [new(Guid.NewGuid(), "kaarte", "Kaarte", null, 0,
                    [Document(Download), Document(Premium, StoryAccessPolicy.AllStoriesMonthlyTierCode), Document(Guid.NewGuid())])]),
            nameof(IStoreProductCatalogService.GetEnabledProductsAsync) => Task.FromResult<IReadOnlyList<StoreProduct>>(
                [StoreProductCatalog.All[0] with { StoreProductId = Product },
                 StoreProductCatalog.All[1] with { StoreProductId = Disabled, IsEnabled = false }]),
            _ => throw new NotSupportedException(method?.Name)
        };
    }
}
