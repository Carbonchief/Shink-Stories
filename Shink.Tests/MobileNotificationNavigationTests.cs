using Shink.Mobile.Navigation;

namespace Shink.Tests;

[TestClass]
public sealed class MobileNotificationNavigationTests
{
    [TestMethod]
    public void ManualNotifications_OpenPublishedContentAndKeepShopInformational()
    {
        var story = MobileNotificationNavigation.Resolve("story_published", "/luister/weer");
        var playlist = MobileNotificationNavigation.Resolve("playlist_featured", "/luister/speellys/reeks-1/stories");
        var product = MobileNotificationNavigation.Resolve("product_featured", "/winkel/produk/boek");

        Assert.AreEqual(MobileNotificationNavigationKind.Story, story.Kind);
        Assert.AreEqual("weer", story.Value);
        Assert.AreEqual(MobileNotificationNavigationKind.Playlist, playlist.Kind);
        Assert.AreEqual("reeks-1", playlist.Value);
        Assert.AreEqual(MobileNotificationNavigationKind.None, product.Kind);
        Assert.IsNull(product.Value);
        Assert.AreEqual(MobileNotificationNavigationKind.None,
            MobileNotificationNavigation.Resolve("playlist_featured", "/luister/speellys/../stories").Kind);
    }

    [TestMethod]
    public void StoryPublished_OpensStoryInsideApp()
    {
        var target = MobileNotificationNavigation.Resolve(
            "story_published",
            "/luister/die-ware-wenner");

        Assert.AreEqual(MobileNotificationNavigationKind.Story, target.Kind);
        Assert.AreEqual("die-ware-wenner", target.Value);
        Assert.AreEqual("luister", target.Source);
    }

    [TestMethod]
    public void StoryPublished_WithoutHref_FallsBackToInAppStoryList()
    {
        var target = MobileNotificationNavigation.Resolve("story_published", null);

        Assert.AreEqual(MobileNotificationNavigationKind.Story, target.Kind);
        Assert.IsNull(target.Value);
    }

    [TestMethod]
    public void CharacterUnlock_OpensUnlockedCharacterInsideApp()
    {
        var target = MobileNotificationNavigation.Resolve(
            "character_unlock",
            "https://schinkstories.com/karakters?karakter=knibbels%20junior");

        Assert.AreEqual(MobileNotificationNavigationKind.Character, target.Kind);
        Assert.AreEqual("knibbels junior", target.Value);
    }

    [TestMethod]
    public void CharacterUnlock_WithoutHref_StillOpensCharacterGallery()
    {
        var target = MobileNotificationNavigation.Resolve("character_unlock", null);

        Assert.AreEqual(MobileNotificationNavigationKind.Character, target.Kind);
        Assert.IsNull(target.Value);
    }

    [TestMethod]
    public void ResourcesAndBlogs_OpenWebsiteWhileUnknownTypesHaveNoDestination()
    {
        var resource = MobileNotificationNavigation.Resolve(
            "resource_document_published",
            "/resources?tipe=aktiwiteite");
        var blog = MobileNotificationNavigation.Resolve("blog_published", "/blog/nuwe-blog");
        var unknown = MobileNotificationNavigation.Resolve("other", "https://example.com");

        Assert.AreEqual(MobileNotificationNavigationKind.ResourceWebsite, resource.Kind);
        Assert.AreEqual("/resources?tipe=aktiwiteite", resource.Value);
        Assert.AreEqual(MobileNotificationNavigationKind.ResourceWebsite, blog.Kind);
        Assert.AreEqual("/blog/nuwe-blog", blog.Value);
        Assert.AreEqual(MobileNotificationNavigationKind.None, unknown.Kind);
    }
}
