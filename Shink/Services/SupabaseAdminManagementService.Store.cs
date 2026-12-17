using System.Text.Json.Serialization;
using Shink.Components.Content;

namespace Shink.Services;

public sealed partial class SupabaseAdminManagementService
{
    private sealed record CollectionLabel([property: JsonPropertyName("slug")] string Slug,
        [property: JsonPropertyName("name")] string Name);

    public async Task<IReadOnlyList<StoreProductCollection>> GetStoreCollectionsAsync(string? adminEmail,
        CancellationToken cancellationToken = default)
    {
        if (!await TryResolveAdminContextAsync(adminEmail, cancellationToken) ||
            !TryBuildSupabaseBaseUri(out var uri) || ResolveApiKey() is not { Length: > 0 } key)
            return [];

        var rows = await FetchRowsAsync<CollectionLabel>(
            new Uri(uri, "rest/v1/store_collections?select=slug,name&order=name.asc"), key, cancellationToken, throwOnFailure: true);
        return StoreProductCollections.All.Concat(rows.Where(row => StoreProductCollections.IsCustom(row.Slug))
            .Select(row => new StoreProductCollection(row.Slug, row.Name, row.Name))).ToArray();
    }

    public async Task<StoreProductCollection?> CreateStoreCollectionAsync(string? adminEmail, string name,
        CancellationToken cancellationToken = default)
    {
        if (!await TryResolveAdminContextAsync(adminEmail, cancellationToken) ||
            !TryBuildSupabaseBaseUri(out var uri) || ResolveApiKey() is not { Length: > 0 } key ||
            StoreProductCollections.Create(name) is not { } collection)
            return null;

        using var request = CreateJsonRequest(HttpMethod.Post, new Uri(uri, "rest/v1/store_collections"), key,
            new { slug = collection.Slug, name = collection.Name }, "return=minimal");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode ? collection : null;
    }

    public async Task<bool> ReorderStoreProductsAsync(string? adminEmail, IReadOnlyList<AdminStoreProductRecord> products,
        CancellationToken cancellationToken = default)
    {
        if (!await TryResolveAdminContextAsync(adminEmail, cancellationToken) ||
            !TryBuildSupabaseBaseUri(out var uri) || ResolveApiKey() is not { Length: > 0 } key ||
            products.Count is < 1 or > 1000 || products.Any(p => p.StoreProductId == Guid.Empty) ||
            products.DistinctBy(p => p.StoreProductId).Count() != products.Count)
            return false;

        using var request = CreateJsonRequest(HttpMethod.Post, new Uri(uri, "rest/v1/rpc/reorder_store_products"), key,
            new { product_ids = products.Select(p => p.StoreProductId), expected_orders = products.Select(p => p.SortOrder) },
            "return=minimal");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return false;
        InvalidateStoreProductCatalogCache();
        return true;
    }
}
