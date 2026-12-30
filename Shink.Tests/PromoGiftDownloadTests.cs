using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using static Shink.Tests.ListenerTestServices;

namespace Shink.Tests;

[TestClass]
public sealed class PromoGiftDownloadTests
{
    [TestMethod]
    public async Task EmailLinkPreservesSignInTargetAndRequiresTheSameAccessAsAnOrdinaryDownload()
    {
        var document = new ResourceDocumentDownload(Guid.NewGuid(), "Kleur saam.pdf", "application/pdf",
            "private", "files/internal.pdf", "all_stories_yearly", null);
        var storageReads = 0;
        await using var factory = new WebApplicationFactory<Shink.Components.App>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                foreach (var worker in services.Where(s => s.ServiceType == typeof(IHostedService)
                    && s.ImplementationType?.Assembly == typeof(Shink.Components.App).Assembly).ToArray())
                    services.Remove(worker);
                services.AddTransient<IStartupFilter, TestListener>();
                services.AddSingleton(Stub<IResourceCatalogService>((name, args) =>
                {
                    Assert.AreEqual(nameof(IResourceCatalogService.GetDocumentDownloadAsync), name);
                    return Task.FromResult((Guid)args[0]! == document.ResourceDocumentId ? document : null);
                }));
                services.AddSingleton(Stub<ISubscriptionLedgerService>((name, args) =>
                {
                    Assert.AreEqual(nameof(ISubscriptionLedgerService.HasActiveSubscriptionForTierAsync), name);
                    return Task.FromResult((string?)args[0] == "member@example.invalid" &&
                        (string?)args[1] == "all_stories_monthly");
                }));
                services.AddSingleton(Stub<IResourceDocumentStorageService>((name, args) =>
                {
                    Assert.AreEqual(nameof(IResourceDocumentStorageService.OpenReadAsync), name);
                    Assert.AreEqual(document.StorageBucket, args[0]);
                    Assert.AreEqual(document.StorageObjectKey, args[1]);
                    storageReads++;
                    return Task.FromResult(new ResourceDocumentStream(
                        new MemoryStream("%PDF-test"u8.ToArray()), document.ContentType, null, null));
                }));
                services.AddSingleton(Stub<IEngagementTrackingService>((_, _) => Task.FromResult(true)));
            });
        });

        var site = new SiteOptions { PublicBaseUrl = "https://localhost/" };
        using var client = factory.CreateClient(new() { BaseAddress = new Uri(site.PublicBaseUrl), AllowAutoRedirect = false });
        var link = new Uri(PromoGiftDownload.GetUrl(site, document.ResourceDocumentId));
        Assert.AreEqual($"https://localhost/media/resources/{document.ResourceDocumentId:D}?download=1", link.AbsoluteUri);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync(link.AbsolutePath)).StatusCode);
        var login = await client.GetAsync(link + "&returnUrl=https://example.invalid");
        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        var target = new Uri(client.BaseAddress!, login.Headers.Location!);
        Assert.AreEqual("/teken-in", target.AbsolutePath);
        Assert.AreEqual(link.PathAndQuery, QueryHelpers.ParseQuery(target.Query)["returnUrl"].Single());

        client.DefaultRequestHeaders.Add("X-Test-Listener", "other@example.invalid");
        var denied = await client.GetAsync(link);
        Assert.IsTrue(denied.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect);
        Assert.AreEqual(0, storageReads);

        client.DefaultRequestHeaders.Remove("X-Test-Listener");
        client.DefaultRequestHeaders.Add("X-Test-Listener", "member@example.invalid");
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(PromoGiftDownload.GetUrl(site, Guid.NewGuid()))).StatusCode);
        var download = await client.GetAsync(link);
        Assert.AreEqual(HttpStatusCode.OK, download.StatusCode);
        Assert.IsTrue(download.Headers.CacheControl!.NoStore);
        Assert.AreEqual("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.AreEqual(document.DownloadFileName, download.Content.Headers.ContentDisposition.FileNameStar);
        Assert.AreEqual("%PDF-test", await download.Content.ReadAsStringAsync());
        var normal = await client.GetAsync(link.AbsolutePath);
        Assert.AreEqual("inline", normal.Content.Headers.ContentDisposition!.DispositionType);
        Assert.AreEqual(2, storageReads);
    }

    [TestMethod]
    public void GiftTemplateUsesTheDownloadAndTitleVariablesInBothFormats()
    {
        static string Load(string extension, [CallerFilePath] string source = "") =>
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(source)!, "..", "resend-templates", $"shink-promo-gift.{extension}"));
        static string[] Variables(string body) =>
            Regex.Matches(body, @"\{\{\{(\w+)\}\}\}").Select(match => match.Groups[1].Value).ToArray();

        var html = Load("html");
        StringAssert.Contains(html, "href=\"{{{DOWNLOAD_URL}}}\"");
        CollectionAssert.AreEquivalent(new[] { "GIFT_TITLE_HTML", "DOWNLOAD_URL" }, Variables(html));
        CollectionAssert.AreEquivalent(new[] { "GIFT_TITLE_TEXT", "DOWNLOAD_URL" }, Variables(Load("txt")));
    }
}
