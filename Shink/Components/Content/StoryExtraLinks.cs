using System.Text.Json;

namespace Shink.Components.Content;

// Only stable catalogue IDs belong in story_details. Titles, access and availability
// are resolved from the current catalogues when a listener opens the story.
public sealed record StoryExtraLinks(IReadOnlyList<Guid> DocumentIds, IReadOnlyList<Guid> ProductIds)
{
    public static StoryExtraLinks Empty { get; } = new([], []);

    internal static StoryExtraLinks? Read(JsonElement details)
    {
        var documents = ReadIds(details, "resource_document_ids");
        var products = ReadIds(details, "store_product_ids");
        return documents.Length + products.Length == 0 ? null : new(documents, products);
    }

    internal void WriteTo(IDictionary<string, object?> details)
    {
        AddIds("resource_document_ids", DocumentIds);
        AddIds("store_product_ids", ProductIds);

        void AddIds(string key, IReadOnlyList<Guid> ids)
        {
            var valid = ids.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (valid.Length > 0) details[key] = valid;
        }
    }

    private static Guid[] ReadIds(JsonElement details, string key) =>
        details.TryGetProperty(key, out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.String && item.TryGetGuid(out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty).Distinct().ToArray()
            : [];
}
