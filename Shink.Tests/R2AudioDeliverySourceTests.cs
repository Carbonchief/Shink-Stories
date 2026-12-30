using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shink.Services;
using System.Runtime.CompilerServices;

namespace Shink.Tests;

[TestClass]
public class R2AudioDeliverySourceTests
{
    [TestMethod]
    public void R2AudioPlaybackRedirectsToSignedReadUrlAfterAuthorization()
    {
        var program = File.ReadAllText(GetRepoPath("Shink", "Program.cs"));

        StringAssert.Contains(program, "audioAccessService.IsTokenValid(slug, token, out var allowsGuestPlayback)");
        StringAssert.Contains(program, "HasRequiredStoryAccessAsync(");
        StringAssert.Contains(program, "ApplyAudioResponseSecurityHeaders(httpContext);");
        StringAssert.Contains(program, "CreateAudioReadUrlAsync(");
        StringAssert.Contains(program, "Results.Redirect(");
        StringAssert.Contains(program, ".RequireRateLimiting(\"audio-stream\")");
        Assert.AreEqual(0, CountOccurrences(program, "ProxyAudioFromOriginAsync("));
    }

    [TestMethod]
    public void R2StorageServiceCreatesSignedAudioGetUrls()
    {
        var storageInterface = File.ReadAllText(GetRepoPath("Shink", "Services", "IStoryMediaStorageService.cs"));
        var storageService = File.ReadAllText(GetRepoPath("Shink", "Services", "CloudflareR2StoryMediaStorageService.cs"));

        StringAssert.Contains(storageInterface, "CreateAudioReadUrlAsync(");
        StringAssert.Contains(storageService, "CreateAudioReadUrlAsync(");
        StringAssert.Contains(storageService, "Verb = HttpVerb.GET");
        StringAssert.Contains(storageService, "GetPreSignedURL(request)");
    }

    [TestMethod]
    public void ContentSecurityPolicyAllowsSignedR2AudioRedirects()
    {
        var program = File.ReadAllText(GetRepoPath("Shink", "Program.cs"));

        StringAssert.Contains(program, "var cloudflareR2Options = app.Services.GetRequiredService<IOptions<CloudflareR2Options>>().Value;");
        StringAssert.Contains(program, "BuildContentSecurityPolicy(httpContext.Request, app.Environment.IsDevelopment(), postHogHostUrl, cspNonce, cloudflareR2Options)");
        StringAssert.Contains(program, "var mediaSources = BuildMediaSources(cloudflareR2Options);");
        StringAssert.Contains(program, "media-src {mediaSources}");
        StringAssert.Contains(program, "r2.cloudflarestorage.com");
    }

    [TestMethod]
    public async Task R2StorageServiceSignsLegacyPublicHostAudioKeysWithoutContactingAzure()
    {
        using var storageService = CreateStorageService();

        var signedUri = await storageService.CreateAudioReadUrlAsync(
            "media.prioritybit.co.za",
            "uploaded/stories/audio/demo.mp3",
            TimeSpan.FromMinutes(30));

        Assert.IsNotNull(signedUri);
        Assert.AreEqual("https", signedUri.Scheme);
        StringAssert.Contains(signedUri.Host, "r2.cloudflarestorage.com");
        StringAssert.Contains(signedUri.AbsoluteUri, "X-Amz-Signature=");
        StringAssert.Contains(signedUri.AbsolutePath, "/schink-test-media/uploaded/stories/audio/demo.mp3");
    }

    [TestMethod]
    public async Task R2StorageServiceSignsReadUrlsEvenWhenMediaRequestWasCanceled()
    {
        using var storageService = CreateStorageService();
        using var canceledRequest = new CancellationTokenSource();
        await canceledRequest.CancelAsync();

        var signedUri = await storageService.CreateAudioReadUrlAsync(
            "media.prioritybit.co.za",
            "uploaded/stories/audio/demo.mp3",
            TimeSpan.FromMinutes(30),
            canceledRequest.Token);

        Assert.IsNotNull(signedUri);
        StringAssert.Contains(signedUri.AbsoluteUri, "X-Amz-Signature=");
    }

    [TestMethod]
    public async Task R2StorageServiceRejectsExternalOrTraversalAudioKeys()
    {
        using var storageService = CreateStorageService();

        var externalUri = await storageService.CreateAudioReadUrlAsync(
            null,
            "https://example.com/audio.mp3",
            TimeSpan.FromMinutes(30));
        var traversalUri = await storageService.CreateAudioReadUrlAsync(
            null,
            "../audio.mp3",
            TimeSpan.FromMinutes(30));

        Assert.IsNull(externalUri);
        Assert.IsNull(traversalUri);
    }

    [TestMethod]
    public async Task R2StorageServiceCreatesSignedVideoGetUrls()
    {
        using var storageService = CreateStorageService();

        var signedUri = await storageService.CreateVideoReadUrlAsync(
            "schink-test-media",
            "uploaded/stories/video/demo.mp4",
            TimeSpan.FromMinutes(30));

        Assert.IsNotNull(signedUri);
        Assert.AreEqual("https", signedUri.Scheme);
        StringAssert.Contains(signedUri.AbsoluteUri, "X-Amz-Signature=");
        StringAssert.Contains(signedUri.AbsolutePath, "/schink-test-media/uploaded/stories/video/demo.mp4");
    }

    [TestMethod]
    [DataRow("media.prioritybit.co.za", "old/song.mp3")]
    [DataRow("schink-test-media", "old/song.mp3")]
    [DataRow(null, "old/song.mp3")]
    [DataRow("schink-private", "old/song.mp3")]
    [DataRow("schink-test-media", "https://media.prioritybit.co.za/old/song.mp3")]
    [DataRow("schink-test-media", "https://0123456789abcdef0123456789abcdef.r2.cloudflarestorage.com/schink-test-media/old/song.mp3")]
    public async Task CutoverSignsOnlyThePrivateCopyAcrossOldAndNewRecords(string? legacyBucket, string key)
    {
        using var storage = CreateStorageService("schink-private");
        var signing = System.Diagnostics.Stopwatch.StartNew();
        var mobile = await storage.CreateAudioReadUrlAsync(legacyBucket, key, TimeSpan.FromHours(4));
        signing.Stop();
        var web = await storage.CreateVideoReadUrlAsync(legacyBucket, "old/video.mp4", TimeSpan.FromMinutes(30));
        Assert.IsNotNull(mobile);
        Assert.IsNotNull(web);
        Assert.AreEqual("/schink-private/old/song.mp3", mobile.AbsolutePath);
        Assert.AreEqual("/schink-private/old/video.mp4", web.AbsolutePath);
        // The SDK computes whole seconds remaining after preparing the signing request.
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(mobile.Query);
        Assert.IsTrue(int.TryParse(query["X-Amz-Expires"], out var seconds));
        Assert.IsTrue(seconds <= 14400 && seconds >= 14400 - Math.Ceiling(signing.Elapsed.TotalSeconds),
            $"Unexpected signed lifetime of {seconds} seconds after {signing.Elapsed.TotalSeconds:F3}s signing.");
        StringAssert.Contains(web.Query, "X-Amz-Signature=");
        Assert.IsNull(await storage.CreateAudioReadUrlAsync(null, "https://unknown.example/file.mp3", TimeSpan.FromMinutes(30)));
    }

    [TestMethod]
    public async Task OnlyPublicArtworkAndBlogUploadsGetAPublicUrl()
    {
        using var storage = CreateStorageService("schink-private");
        var audio = await storage.CreateAudioDirectUploadAsync("sample", "track.mp3", "audio/mpeg");
        var video = await storage.CreateVideoDirectUploadAsync("sample", "clip.mp4", "video/mp4");
        var blog = await storage.CreatePublicBlogVideoUploadAsync("blog-sample", "clip.mp4", "video/mp4");
        var image = await storage.CreateImageDirectUploadAsync("sample", StoryImageKind.Cover, "art.png", "image/png");
        foreach (var upload in new[] { audio, video })
        {
            Assert.IsNull(upload.PublicUrl);
            Assert.AreEqual("schink-private", upload.Bucket);
            Assert.AreEqual("/schink-private/" + upload.ObjectKey, new Uri(upload.UploadUrl).AbsolutePath);
            StringAssert.Contains(upload.UploadUrl, "X-Amz-Signature=");
        }
        foreach (var upload in new[] { blog, image })
        {
            Assert.AreEqual("schink-test-media", upload.Bucket);
            Assert.AreEqual("https://media.prioritybit.co.za/" + upload.ObjectKey, upload.PublicUrl);
            Assert.AreEqual("/schink-test-media/" + upload.ObjectKey, new Uri(upload.UploadUrl).AbsolutePath);
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("schink-test-media")]
    public async Task PrivateUploadsNeverFallBackToPublicStorage(string privateBucket)
    {
        using var storage = CreateStorageService(privateBucket);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            storage.CreateAudioDirectUploadAsync("sample", "track.mp3", "audio/mpeg"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            storage.UploadVideoAsync("sample", "clip.mp4", "video/mp4", Stream.Null));
    }

    private static int CountOccurrences(string value, string search)
    {
        var count = 0;
        var startIndex = 0;
        while (true)
        {
            var index = value.IndexOf(search, startIndex, StringComparison.Ordinal);
            if (index < 0)
            {
                return count;
            }

            count++;
            startIndex = index + search.Length;
        }
    }

    private static string GetRepoPath(params string[] segments)
    {
        var parts = new[]
        {
            Path.GetDirectoryName(GetSourceFilePath())!,
            ".."
        }.Concat(segments).ToArray();

        return Path.GetFullPath(Path.Combine(parts));
    }

    private static string GetSourceFilePath([CallerFilePath] string path = "") => path;

    private static CloudflareR2StoryMediaStorageService CreateStorageService(string privateBucket = "") =>
        new(
            Options.Create(new CloudflareR2Options
            {
                PublicBaseUrl = "media.prioritybit.co.za",
                AccountId = "0123456789abcdef0123456789abcdef",
                BucketName = "schink-test-media",
                PrivateMediaBucketName = privateBucket,
                AccessKeyId = "test-access-key",
                SecretAccessKey = "test-secret-key"
            }),
            NullLogger<CloudflareR2StoryMediaStorageService>.Instance);
}
