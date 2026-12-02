using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shink.Tests;

[TestClass]
public sealed class MobileIosBackgroundFileLockSourceTests
{
    [TestMethod]
    public void IosAppDisablesImplicitFileStreamLocksAtRuntimeStartup()
    {
        var project = System.Xml.Linq.XDocument.Load(GetRepoPath("Shink.Mobile", "Shink.Mobile.csproj"));
        var setting = project.Descendants("RuntimeHostConfigurationOption")
            .Single(option => (string?)option.Attribute("Include") == "System.IO.DisableFileLocking");
        Assert.AreEqual("true", (string?)setting.Attribute("Value"));
        StringAssert.Contains((string)setting.Parent!.Attribute("Condition")!, "== 'ios'");
    }

    [TestMethod]
    public void IosHttpClientsAvoidPersistentSessionStores()
    {
        var handler = File.ReadAllText(GetRepoPath("Shink.Mobile", "Platforms", "iOS", "IosHttpHandler.cs"));
        var apiClient = File.ReadAllText(GetRepoPath("Shink.Mobile", "Services", "MobileApiClient.cs"));
        var startup = File.ReadAllText(GetRepoPath("Shink.Mobile", "MauiProgram.cs"));

        StringAssert.Contains(handler, "NSUrlSessionConfiguration.EphemeralSessionConfiguration");
        StringAssert.Contains(apiClient, "var handler = IosHttpHandler.Create();");
        StringAssert.Contains(apiClient, "handler.CookieContainer = _cookieContainer;");
        StringAssert.Contains(apiClient, "_videoAuthorizationClient = CreateHttpClient(allowAutoRedirect: false);");
        StringAssert.Contains(startup, "ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(");
        StringAssert.Contains(startup, "IosHttpHandler.Create));");
    }

    [TestMethod]
    public void ImageCacheWorkersStopBeforeIosSuspendsTheApp()
    {
        var lifecycle = File.ReadAllText(GetRepoPath(
            "Shink.Mobile",
            "Services",
            "MobileAppLifecycleService.cs"));
        var apiClient = File.ReadAllText(GetRepoPath(
            "Shink.Mobile",
            "Services",
            "MobileApiClient.cs"));

        StringAssert.Contains(lifecycle, "_apiClient.SuspendImageCacheActivity();");
        StringAssert.Contains(lifecycle, "BeginIosImageCacheQuiescence(imageCacheQuiescence);");
        StringAssert.Contains(lifecycle, "application.BeginBackgroundTask(");
        StringAssert.Contains(lifecycle, "_apiClient.ResumeImageCacheActivity();");
        StringAssert.Contains(apiClient, "_imageCacheWorkers.GetOrStart(imageUrl, CacheImageCoreAsync)");
        StringAssert.Contains(lifecycle, "await imageCacheQuiescence.ConfigureAwait(false)");
        Assert.DoesNotContain("imageCacheQuiescence.WaitAsync", lifecycle);
        StringAssert.Contains(apiClient, "CacheImageCoreWithinSlotAsync(imageUrl, activityToken)");
        StringAssert.Contains(apiClient, "CopyToAsync(fileStream, cancellationToken)");
        StringAssert.Contains(apiClient, "IosImageCacheOptimizer.EnsureOptimized(cachePath, cancellationToken)");
        Assert.IsFalse(
            ExtractImageCacheCore(apiClient).Contains("CancellationToken.None", StringComparison.Ordinal),
            "Image cache file work must remain cancellable before iOS suspension.");
    }

    private static string ExtractImageCacheCore(string source)
    {
        var start = source.IndexOf(
            "private async Task<string?> CacheImageCoreAsync",
            StringComparison.Ordinal);
        var end = source.IndexOf(
            "private static void MaintainImageCache",
            start,
            StringComparison.Ordinal);
        Assert.IsTrue(start >= 0 && end > start, "Could not locate the image cache worker source.");
        return source[start..end];
    }

    private static string GetRepoPath(params string[] relativeSegments)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine([current.FullName, .. relativeSegments]);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Could not locate repository file: {Path.Combine(relativeSegments)}");
    }
}
