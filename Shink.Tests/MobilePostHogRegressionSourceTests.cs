using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shink.Tests;

[TestClass]
public sealed class MobilePostHogRegressionSourceTests
{
    [TestMethod]
    public void GuestStoryTrackingKeepsAnalyticsWithoutSendingAccountRequests()
    {
        var source = ReadApiClient();
        var view = Slice(source, "public async Task TrackStoryViewAsync(", "public async Task TrackStoryListenAsync(");
        var listen = Slice(source, "public async Task TrackStoryListenAsync(", "private Task<T?> GetAsync<T>(");
        var flush = Slice(source, "public async Task FlushQueuedStoryListensAsync(", "private static async Task<IReadOnlyList<QueuedStoryListenEvent>>");

        StringAssert.Matches(view, new System.Text.RegularExpressions.Regex(
            @"if \(_sessionState\.Current\.IsSignedIn\)\s*\{\s*await PostAsync"));
        StringAssert.Matches(view, new System.Text.RegularExpressions.Regex(
            @"cancellationToken\);\s*\}\s*_analytics\.TrackEvent\(""mobile_story_viewed"""));
        StringAssert.Matches(listen, new System.Text.RegularExpressions.Regex(
            @"if \(!_sessionState\.Current\.IsSignedIn\)\s*\{\s*TrackStoryListened\(trackingEvent, newNotificationsCreated: 0\);\s*return;\s*\}"));
        Assert.IsTrue(listen.IndexOf("return;", listen.IndexOf("TrackStoryListened", StringComparison.Ordinal), StringComparison.Ordinal)
            < listen.IndexOf("SendStoryListenTrackingAsync", StringComparison.Ordinal));
        StringAssert.Contains(listen, "await EnqueueStoryListenAsync(trackingEvent, cancellationToken);");
        StringAssert.Contains(flush, "if (!_sessionState.Current.IsSignedIn ||");
    }

    [TestMethod]
    public void AndroidGetOwnsTheResponseOnTheWorkerUntilAfterDisposal()
    {
        var source = ReadApiClient();
        var entry = Slice(source, "private Task<T?> GetAsync<T>(", "private async Task<T?> GetCoreAsync<T>(");
        var core = Slice(source, "private async Task<T?> GetCoreAsync<T>(", "private async Task<HttpResponseMessage> SendGetWithTransientRetryAsync(");

        StringAssert.Matches(entry, new System.Text.RegularExpressions.Regex(
            @"#if ANDROID\s+[^#]+if \(MainThread\.IsMainThread\)\s*\{\s*return Task\.Run\(\(\) => GetCoreAsync<T>\(path, cancellationToken\), cancellationToken\);\s*\}\s*#endif"));
        StringAssert.Contains(core, "using var response = await SendGetWithTransientRetryAsync(path, cancellationToken);");
        StringAssert.Contains(core, "await ReadJsonResponseAsync<T>(response, path, cancellationToken);");
    }

    [TestMethod]
    public void MobileHttpErrorsDoNotExposeHtmlErrorPages()
    {
        var source = ReadApiClient();
        var error = Slice(source, "private static async Task EnsureSuccessAsync(", "private static string ExtractErrorMessage(");
        StringAssert.Matches(error, new System.Text.RegularExpressions.Regex(
            @"IsHtmlResponse\(response\)\s*\|\|\s*LooksLikeHtml\(body\)\s*\?[^:]+:\s*ExtractErrorMessage\(body\)"));
    }

    private static string Slice(string source, string start, string next)
    {
        var begin = source.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(begin >= 0, $"Couldn't find {start}.");
        var end = source.IndexOf(next, begin + start.Length, StringComparison.Ordinal);
        Assert.IsTrue(end > begin, $"Couldn't find {next} after {start}.");
        return source[begin..end];
    }

    private static string ReadApiClient([CallerFilePath] string testPath = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath)!, "..", "Shink.Mobile", "Services", "MobileApiClient.cs"));
}
