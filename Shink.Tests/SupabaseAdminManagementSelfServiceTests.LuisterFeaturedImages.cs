using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Content;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LuisterFeaturedImages_SaveUsesTheLoadedRevisionAndPreservesOtherSettings(bool concurrentEdit)
    {
        var revision = DateTimeOffset.Parse("2026-12-01T09:12:11.123456Z");
        var original = new LuisterFeaturedImage(Guid.NewGuid(), Guid.NewGuid(), "/first.png", "Eerste prent");
        var second = new LuisterFeaturedImage(Guid.NewGuid(), Guid.NewGuid(), "/second.png", "Tweede prent", "https://example.com/story");
        bool patched = false;
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");

            Assert.AreEqual("/rest/v1/story_playlists", request.RequestUri!.AbsolutePath);
            Assert.Contains("system_key=eq.speellyste", request.RequestUri.Query);
            if (request.Method == HttpMethod.Get)
            {
                return JsonResponse(JsonSerializer.Serialize(new[] { new { updated_at = revision, luister_featured_images = new[] { original } } }));
            }

            Assert.AreEqual(HttpMethod.Patch, request.Method);
            Assert.Contains("updated_at=eq." + revision.ToString("O"), Uri.UnescapeDataString(request.RequestUri.Query));
            using var body = JsonDocument.Parse(request.Content!.ReadAsStream());
            Assert.HasCount(1, body.RootElement.EnumerateObject().ToArray());
            var images = body.RootElement.GetProperty("luister_featured_images");
            Assert.AreEqual(original.Id, images[0].GetProperty("id").GetGuid());
            Assert.AreEqual(second.AfterPlaylistId, images[1].GetProperty("afterPlaylistId").GetGuid());
            Assert.IsFalse(images[0].TryGetProperty("linkUrl", out _));
            Assert.AreEqual(second.LinkUrl, images[1].GetProperty("linkUrl").GetString());
            patched = true;
            return JsonResponse(concurrentEdit ? "[]" : $$"""[{"playlist_id":"{{Guid.NewGuid()}}"}]""");
        }));

        var saved = await service.GetLuisterFeaturedImagesAsync("admin@example.com");
        Assert.IsNotNull(saved);
        Assert.AreEqual(original, saved.Images.Single());
        var success = await service.SaveLuisterFeaturedImagesAsync("admin@example.com", saved.UpdatedAt, [original, second]);
        Assert.IsTrue(patched);
        Assert.AreEqual(!concurrentEdit, success);
    }
}
