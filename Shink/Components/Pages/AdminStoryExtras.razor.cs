using Microsoft.AspNetCore.Components;
using Shink.Components.Content;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminStoryExtras : IDisposable
{
    [Parameter, EditorRequired] public StoryExtraLinks Links { get; set; } = StoryExtraLinks.Empty;
    [Parameter] public EventCallback<StoryExtraLinks> LinksChanged { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter] public string? StoryTitle { get; set; }
    [Parameter] public string? StoryImage { get; set; }
    [Parameter] public bool InStoryTab { get; set; }
    [Parameter] public bool Disabled { get; set; }
    [Inject] private IResourceCatalogService Catalog { get; set; } = default!;
    [Inject] private IStoreProductCatalogService Store { get; set; } = default!;
    [Inject] private ILogger<AdminStoryExtras> Logger { get; set; } = default!;

    private enum Filter { All, Downloads, Winkel, Linked }
    private sealed record Option(Guid Id, bool Product, string Name, string Detail, string? Image,
        string Category = "", string Alias = "", string Keywords = "", bool Restricted = false, bool Missing = false)
    {
        public StoryExtraSearch Search { get; } = new(Name, Alias, $"{Category} {Detail} {Keywords}");
    }

    private const int PageSize = 40;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<Guid, ResourceDocumentItem> documents = [];
    private readonly Dictionary<Guid, StoreProduct> products = [];
    private readonly List<Option> options = [];
    private static readonly Filter[] Filters = Enum.GetValues<Filter>();
    private Filter filter;
    private StoryExtraLinks? previousLinks;
    private readonly string searchId = $"extras-search-{Guid.NewGuid():N}";
    private ElementReference searchInput;
    private bool loading, failed;
    private string query = string.Empty;
    private string category = string.Empty;
    private int limit = PageSize;
    private int LinkedCount => Links.DocumentIds.Count + Links.ProductIds.Count;

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string FilterLabel(Filter value) => value switch
    {
        Filter.Downloads => T("Aflaaie", "Downloads"),
        Filter.Winkel => "Winkel",
        Filter.Linked => T("Gekoppel", "Linked"),
        _ => T("Alles", "All")
    };

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        loading = true;
        failed = false;
        try
        {
            var resources = Catalog.GetResourceTypesAsync(lifetime.Token);
            var winkel = Store.GetEnabledProductsAsync(lifetime.Token);
            await Task.WhenAll(resources, winkel);
            options.Clear();
            documents.Clear();
            products.Clear();
            foreach (var type in resources.Result)
            {
                foreach (var doc in type.Documents)
                {
                    if (doc.ResourceDocumentId == Guid.Empty || !documents.TryAdd(doc.ResourceDocumentId, doc)) continue;
                    options.Add(new(doc.ResourceDocumentId, false, doc.Title, type.Name, doc.PreviewUrl,
                        type.Name, doc.FileName, "pdf download aflaai hulpbron", !string.IsNullOrWhiteSpace(doc.RequiredTierCode)));
                }
            }
            foreach (var item in winkel.Result)
            {
                if (!item.IsEnabled || item.StoreProductId is not { } id || id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(item.Slug) || !products.TryAdd(id, item)) continue;
                var englishCategory = StoreProductCollections.Find(item.CollectionSlug)?.EnglishName;
                options.Add(new(id, true, item.Name, StoreCheckoutRules.FormatZar(item.UnitPriceZar), item.ImagePath,
                    item.CollectionName, item.Slug, $"winkel product produk {englishCategory} {item.CollectionSlug}"));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load story extra options.");
            failed = true;
        }
        finally { loading = false; }
    }

    private IEnumerable<Option> MissingOptions()
    {
        foreach (var id in Links.DocumentIds.Where(id => !documents.ContainsKey(id)))
            yield return new(id, false, T("Dokument nie beskikbaar nie", "Unavailable download"), id.ToString("D")[..8], null, Missing: true);
        foreach (var id in Links.ProductIds.Where(id => !products.ContainsKey(id)))
            yield return new(id, true, T("Produk nie beskikbaar nie", "Unavailable product"), id.ToString("D")[..8], null, Missing: true);
    }

    private bool IsLinked(Option item) => (item.Product ? Links.ProductIds : Links.DocumentIds).Contains(item.Id);

    private string[] Categories() => filter is Filter.Downloads or Filter.Winkel
        ? options.Where(item => item.Product == (filter == Filter.Winkel))
            .Select(item => item.Category).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray()
        : [];

    private (Option[] Items, int Suggested) Matches()
    {
        var terms = StoryExtraSearch.Words(query);
        var storyTerms = StoryExtraSearch.StoryTerms(StoryTitle);
        var ranked = MissingOptions().Concat(options)
            .Where(item => category.Length == 0 || string.Equals(item.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(item => filter switch
            {
                Filter.Downloads => !item.Product,
                Filter.Winkel => item.Product,
                Filter.Linked => IsLinked(item),
                _ => true
            })
            .Select(item => (Item: item, Rank: item.Search.SearchRank(terms),
                Score: item.Missing ? 0 : item.Search.Relevance(storyTerms)))
            .Where(match => match.Rank >= 0)
            .OrderByDescending(match => match.Rank)
            .ThenByDescending(match => match.Score)
            .ToArray();
        var suggested = terms.Length == 0 && filter != Filter.Linked
            ? ranked.Count(match => match.Score > 0) : 0;
        return (ranked.Select(match => match.Item).ToArray(), suggested);
    }

    private void SetFilter(Filter value)
    {
        if (filter != value) category = string.Empty;
        filter = value;
        limit = PageSize;
    }

    private async Task ClearSearchAsync()
    {
        query = string.Empty;
        limit = PageSize;
        await searchInput.FocusAsync();
    }

    private Task ResetAsync()
    {
        SetFilter(Filter.All);
        return ClearSearchAsync();
    }

    private Task UndoAsync()
    {
        if (Disabled || previousLinks is null) return Task.CompletedTask;
        var original = previousLinks;
        previousLinks = null;
        return LinksChanged.InvokeAsync(original);
    }

    private Task ToggleAsync(Option item)
    {
        if (Disabled) return Task.CompletedTask;
        previousLinks = Links;
        var ids = item.Product ? Links.ProductIds : Links.DocumentIds;
        Guid[] updated = IsLinked(item) ? ids.Where(id => id != item.Id).ToArray() : [.. ids, item.Id];
        return LinksChanged.InvokeAsync(item.Product
            ? Links with { ProductIds = updated }
            : Links with { DocumentIds = updated });
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
