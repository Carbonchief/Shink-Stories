namespace Shink.Services;

public sealed class SiteOptions
{
    public const string SectionName = "Site";

    public string PublicBaseUrl { get; set; } = "https://www.schink.co.za";

    public string PublicUrl(string path) =>
        $"{PublicBaseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
}
