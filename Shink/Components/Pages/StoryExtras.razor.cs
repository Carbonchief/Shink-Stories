using Microsoft.AspNetCore.Components;
using Shink.Components.Content;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class StoryExtras : IDisposable
{
    [Parameter, EditorRequired] public StoryExtraLinks Links { get; set; } = StoryExtraLinks.Empty;
    [Parameter, EditorRequired] public string Email { get; set; } = string.Empty;
    [Inject] private IResourceCatalogService ResourcesCatalog { get; set; } = default!;
    [Inject] private IStoreProductCatalogService Store { get; set; } = default!;
    [Inject] private ISubscriptionLedgerService Ledger { get; set; } = default!;
    [Inject] private ILogger<StoryExtras> Logger { get; set; } = default!;

    private readonly CancellationTokenSource lifetime = new();
    private IReadOnlyList<ResourceDocumentItem> documents = [];
    private IReadOnlyList<StoreProduct> products = [];

    // The parent keys this component by story, account and links.
    protected override async Task OnInitializedAsync()
    {
        if (string.IsNullOrWhiteSpace(Email)) return;
        await Task.WhenAll(LoadDocumentsAsync(lifetime.Token), LoadProductsAsync(lifetime.Token));
    }

    private async Task LoadDocumentsAsync(CancellationToken token)
    {
        if (Links.DocumentIds.Count == 0) return;
        try
        {
            var types = await ResourcesCatalog.GetResourceTypesAsync(token);
            var available = types.SelectMany(type => type.Documents).ToDictionary(item => item.ResourceDocumentId);
            var linked = Links.DocumentIds.Select(id => available.GetValueOrDefault(id)).OfType<ResourceDocumentItem>().ToArray();
            documents = linked.Where(item => string.IsNullOrWhiteSpace(item.RequiredTierCode)).ToArray();
            if (documents.Count == linked.Length) return;

            var tiers = await Ledger.GetActiveTierCodesAsync(Email, token);
            documents = linked.Where(item => item.IsAvailableFor(tiers)).ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogWarning(ex, "Could not load story downloads."); }
    }

    private async Task LoadProductsAsync(CancellationToken token)
    {
        if (Links.ProductIds.Count == 0) return;
        try
        {
            var catalog = await Store.GetEnabledProductsAsync(token);
            var available = catalog.Where(item => item.IsEnabled && item.StoreProductId.HasValue && !string.IsNullOrWhiteSpace(item.Slug))
                .ToDictionary(item => item.StoreProductId!.Value);
            products = Links.ProductIds.Select(id => available.GetValueOrDefault(id)).OfType<StoreProduct>().ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogWarning(ex, "Could not load story products."); }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
