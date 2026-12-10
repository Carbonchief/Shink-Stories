namespace Shink.Utilities;

internal static class SearchSnippet
{
    public static string? FirstParagraph(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return System.Text.RegularExpressions.Regex.Split(text.Trim(), @"\r?\n[^\S\r\n]*\r?\n")[0].Trim();
    }
}
