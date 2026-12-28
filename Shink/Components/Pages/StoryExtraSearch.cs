using Shink.Components.Content;

namespace Shink.Components.Pages;

// Build the searchable text once per catalogue item. Only names and filenames
// influence suggestions, so sharing a category never implies a story match.
internal sealed class StoryExtraSearch(string name, string filenameOrSlug, string keywords)
{
    private readonly string title = StoreSlug.FromName(name);
    private readonly string[] words = Words($"{name} {filenameOrSlug}");
    private readonly string searchable = StoreSlug.FromName($"{name} {filenameOrSlug} {keywords}");

    internal static string[] Words(string? text) =>
        StoreSlug.FromName(text ?? "").Split('-', StringSplitOptions.RemoveEmptyEntries);

    internal static string[] StoryTerms(string? storyTitle) =>
        Words(storyTitle).Where(word => word.Length >= 3 && word is not
            ("die" or "van" or "vir" or "met" or "wat" or "oor" or "aan" or "het" or "nie" or "ons"
            or "storie" or "stories" or "the" or "and" or "for" or "with" or "story"))
            .Distinct().ToArray();

    internal int Relevance(string[] terms)
    {
        if (terms.Length == 0) return 0;
        var hits = terms.Where(term => words.Contains(term)).ToArray();
        if (hits.Length == terms.Length) return 3;
        if (hits.Length >= 2) return 2;
        return hits.Length == 1 && hits[0].Length >= 6 ? 1 : 0;
    }

    internal int SearchRank(string[] terms)
    {
        if (terms.Length == 0) return 0;
        if (!terms.All(term => searchable.Contains(term, StringComparison.Ordinal))) return -1;
        if (title == string.Join('-', terms)) return 3;
        return terms.All(term => title.Contains(term, StringComparison.Ordinal)) ? 2 : 1;
    }
}
