namespace Shink.Services;

internal static class PromoGiftDownload
{
    // Use the normal resource route so an email never exposes a storage URL or grants access.
    public static string GetUrl(SiteOptions site, Guid documentId) => site.PublicUrl(PathFor(documentId));

    public static string PathFor(Guid documentId) => $"/media/resources/{documentId:D}?download=1";
}
