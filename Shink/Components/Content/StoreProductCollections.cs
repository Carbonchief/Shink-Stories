namespace Shink.Components.Content;

public sealed record StoreProductCollection(string Slug, string Name, string EnglishName);

public static class StoreProductCollections
{
    public const string Books = "kinderboeke";
    public const string StoryBuddies = "storietjommies";
    public const string Bundles = "pakkette";

    public static IReadOnlyList<StoreProductCollection> All { get; } =
    [
        new(Books, "Kinderboeke", "Children's books"),
        new(StoryBuddies, "StorieTjommies", "Story buddies"),
        new(Bundles, "Pakkette", "Bundles")
    ];

    public static StoreProductCollection? Create(string name)
    {
        var label = System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"\s+", " ");
        if (label.Length is < 1 or > 60) return null;

        var slug = StoreSlug.FromName(label);
        return slug.Length == 0 || Find(slug) is not null ? null : new("custom-" + slug, label, label);
    }

    public static bool IsCustom(string? slug) => slug is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(slug, @"^custom-[a-z0-9]+(-[a-z0-9]+)*$");

    public static StoreProductCollection? Find(string? slug) => All.FirstOrDefault(collection =>
        string.Equals(collection.Slug, slug?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static StoreProductCollection GetOrDefault(string? slug) => Find(slug) ?? All[1];
}

public static class StoreSlug
{
    public static string FromName(string label)
    {
        var plain = new string(label.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        return System.Text.RegularExpressions.Regex.Replace(plain.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }

    public static string Suggest(string name, IEnumerable<string> existing)
    {
        var slug = FromName(name);
        if (slug.Length == 0) return string.Empty;
        var used = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefix = slug[..Math.Min(114, slug.Length)].TrimEnd('-');
        var candidate = prefix;
        for (var suffix = 2; used.Contains(candidate); suffix++)
            candidate = $"{prefix}-{suffix}";
        return candidate;
    }
}
