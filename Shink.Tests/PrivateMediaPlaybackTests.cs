using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Content;
using Shink.Services;
using static Shink.Tests.ListenerTestServices;

namespace Shink.Tests;

[TestClass]
public class PrivateMediaPlaybackTests
{
    [TestMethod]
    public async Task WebAndMobileRespectListenerAccessAfterPrivateBucketCutover()
    {
        var paid = new StoryItem("paid", "Story", "", "/cover.png", "old/audio.mp3",
            AudioProvider: "r2", AudioBucket: "media.example.invalid");
        StoryItem[] stories = [paid, paid with { Slug = "free", AudioFileName = "free.mp3", AccessLevel = "free" },
            paid with { Slug = "movie", StoryType = "video", VideoBucket = "legacy", VideoObjectKey = "video.mp4" }];
        await using var factory = new WebApplicationFactory<Shink.Components.App>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                foreach (var worker in services.Where(s => s.ServiceType == typeof(IHostedService)
                    && s.ImplementationType?.Assembly == typeof(Shink.Components.App).Assembly).ToArray())
                    services.Remove(worker);
                services.AddTransient<IStartupFilter, TestListener>();
                services.PostConfigure<CloudflareR2Options>(options =>
                {
                    options.AccountId = new string('a', 32);
                    options.AccessKeyId = "fixture";
                    options.SecretAccessKey = "fixture";
                    options.PublicBaseUrl = "https://media.example.invalid";
                    options.BucketName = "legacy";
                    options.PrivateMediaBucketName = "private-test";
                });
                services.AddSingleton(Stub<IStoryCatalogService>((name, args) => name switch
                {
                    nameof(IStoryCatalogService.FindLuisterBySlugAsync) or
                    nameof(IStoryCatalogService.FindAnyBySlugAsync) =>
                        Task.FromResult(stories.SingleOrDefault(s => s.Slug == (string?)args[0])),
                    nameof(IStoryCatalogService.GetFreeStoriesAsync) => Task.FromResult<IReadOnlyList<StoryItem>>([stories[1]]),
                    nameof(IStoryCatalogService.GetLuisterStoriesAsync) => Task.FromResult<IReadOnlyList<StoryItem>>(stories),
                    _ => throw new InvalidOperationException(name)
                }));
                services.AddSingleton(Stub<ISubscriptionLedgerService>((name, args) =>
                {
                    var subscribed = (string?)args[0] == "paid@example.invalid";
                    return name switch
                    {
                        nameof(ISubscriptionLedgerService.HasActivePaidSubscriptionAsync) or
                        nameof(ISubscriptionLedgerService.HasActiveSubscriptionForTierAsync) => Task.FromResult(subscribed),
                        nameof(ISubscriptionLedgerService.GetActiveTierCodesAsync) =>
                            Task.FromResult<IReadOnlyList<string>>(subscribed ? ["all_stories_monthly"] : []),
                        _ => throw new InvalidOperationException(name)
                    };
                }));
                services.AddSingleton(Stub<IStoryFavoriteService>((_, _) => Task.FromResult<IReadOnlyList<string>>([])));
            });
        });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var tokens = factory.Services.GetRequiredService<IAudioAccessService>();
        var url = tokens.CreateSignedAudioUrl("paid");
        StringAssert.StartsWith(url, "/media/audio/paid?token=");
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/stories/old/audio.mp3")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync(
            tokens.CreateSignedAudioUrl("paid", allowsGuestPlayback: true))).StatusCode);
        var guest = await client.GetAsync(tokens.CreateSignedAudioUrl("free", allowsGuestPlayback: true));
        AssertRedirect(guest, "/private-test/free.mp3");

        client.DefaultRequestHeaders.Add("X-Test-Listener", "paid@example.invalid");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync("/media/audio/paid")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync(
            tokens.CreateSignedAudioUrl("paid", TimeSpan.FromMinutes(-1)))).StatusCode);
        AssertRedirect(await client.GetAsync(url), "/private-test/old/audio.mp3");
        foreach (var (slug, tag, expected) in new[]
        {
            ("free", "audio", "/private-test/free.mp3"),
            ("paid", "audio", "/private-test/old/audio.mp3"),
            ("movie", "video", "/private-test/video.mp4")
        })
        {
            var page = await client.GetStringAsync("/luister/" + slug);
            var player = Regex.Match(page, $"<{tag}\\b[^>]+>");
            Assert.IsTrue(player.Success, slug);
            StringAssert.Contains(player.Value, "controlslist=\"nodownload");
            var source = Regex.Match(player.Value, "src=\"([^\"]+)\"");
            var signedUrl = WebUtility.HtmlDecode(source.Groups[1].Value);
            StringAssert.StartsWith(signedUrl, $"/media/{tag}/{slug}?token=");
            Assert.IsFalse(page.Contains("r2.cloudflarestorage.com/", StringComparison.OrdinalIgnoreCase));
            AssertRedirect(await client.GetAsync(signedUrl), expected);
        }

        client.DefaultRequestHeaders.Add("X-Schink-Mobile-App", "1");
        var mobile = await client.GetFromJsonAsync<Mobile.Models.MobileStoryDetailResponse>("/api/mobile/stories/paid");
        Assert.IsFalse(mobile!.RequiresSubscription);
        Assert.AreEqual("/private-test/old/audio.mp3", new Uri(mobile.AudioUrl!).AbsolutePath);
        StringAssert.Contains(mobile.AudioUrl, "X-Amz-Signature=");
        var video = await client.GetFromJsonAsync<Mobile.Models.MobileStoryDetailResponse>("/api/mobile/stories/movie");
        Assert.IsNull(video!.AudioUrl);
        StringAssert.Contains(video.VideoUrl!, "/media/video/movie?token=");
        AssertRedirect(await client.GetAsync(video.VideoUrl), "/private-test/video.mp4");
        client.DefaultRequestHeaders.Remove("X-Test-Listener");
        client.DefaultRequestHeaders.Add("X-Test-Listener", "unpaid@example.invalid");
        var locked = await client.GetFromJsonAsync<Mobile.Models.MobileStoryDetailResponse>("/api/mobile/stories/paid");
        Assert.IsTrue(locked!.RequiresSubscription);
        Assert.IsNull(locked.AudioUrl);
        Assert.IsNull(locked.VideoUrl);

        static void AssertRedirect(HttpResponseMessage response, string path)
        {
            Assert.AreEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
            Assert.AreEqual(path, response.Headers.Location!.AbsolutePath);
            StringAssert.Contains(response.Headers.Location.Query, "X-Amz-Signature=");
            Assert.IsTrue(response.Headers.CacheControl!.NoStore);
            Assert.AreEqual("same-origin", response.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        }
    }
}
