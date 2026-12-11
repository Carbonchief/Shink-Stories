using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Content;

namespace Shink.Tests;

[TestClass]
public class StoryImagePathTests
{
    [TestMethod]
    public void StoryCoversAndThumbnailsUseTheirDirectCloudflareUrls()
    {
        const string cover = "https://media.prioritybit.co.za/uploaded/stories/images/cover%20art.jpg";
        const string thumb = "https://media.prioritybit.co.za/uploaded/stories/images/thumbnail.webp";
        var story = new StoryItem("story", "Story", "", cover, "private-audio", thumb);
        Assert.AreEqual(cover, story.BrowserCoverPath);
        Assert.AreEqual(thumb, story.BrowserThumbnailPath);
        Assert.AreEqual(cover, (story with { ThumbnailFileName = null }).BrowserThumbnailPath);
        Assert.AreEqual(thumb, (story with { ThumbnailFileName = "/media/image?src=" + Uri.EscapeDataString(thumb) }).BrowserThumbnailPath);
    }

    [TestMethod]
    public void LegacyLocalCoversKeepTheirThumbnailDirectory()
    {
        var story = new StoryItem("story", "Story", "", "Die Storie.jpg", "private-audio");
        Assert.AreEqual("/stories/Die%20Storie.jpg", story.BrowserCoverPath);
        Assert.AreEqual("/stories/thumbs/Die%20Storie.jpg", story.BrowserThumbnailPath);
    }

    [TestMethod]
    [DataRow("https://media.prioritybit.co.za/uploaded/stories/audio/story.mp3")]
    [DataRow("https://other.example/cover.jpg")]
    public void StoredProxyLinksOnlyUnwrapForPublicCloudflareImages(string source)
    {
        var proxyPath = "/media/image?src=" + Uri.EscapeDataString(source);
        var story = new StoryItem("story", "Story", "", proxyPath, "private-audio");
        Assert.AreEqual(proxyPath, story.BrowserCoverPath);
    }

    [TestMethod]
    public void GenericMediaImageUrlsAreServedThroughLocalProxy()
    {
        const string source = "https://media.prioritybit.co.za/uploaded/stories/images/2026/04/storie-hoekie-cover.jpg";

        var rewritten = StoryItem.RewriteImagePathForBrowser(source);

        Assert.AreEqual(
            $"/media/image?src={Uri.EscapeDataString(source)}",
            rewritten);
    }

    [TestMethod]
    public void OtherAbsoluteImageUrlsStayAbsolute()
    {
        const string source = "https://example.com/image.jpg";

        var rewritten = StoryItem.RewriteImagePathForBrowser(source);

        Assert.AreEqual(source, rewritten);
    }
}
