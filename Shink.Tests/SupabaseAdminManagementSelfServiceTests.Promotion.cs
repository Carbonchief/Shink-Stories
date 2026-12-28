using System.Text.Json;
using Shink.Services;
using Shink.Components.Pages;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    private static WebsitePromotion SamplePromotion() => new(Guid.NewGuid(), "/branding/promo.webp",
        "Ontdek die nuwe boek", "/winkel", false, true, true, 2, true);

    [TestMethod]
    [DataRow("2027-01-01T00:15", "2026-12-31T22:15:00Z")]
    [DataRow("2027-06-22T18:00", "2027-06-22T16:00:00Z")]
    public void Promotion_SastDatesRoundTripThroughStorage(string input, string expectedUtc)
    {
        var start = PromotionSchedule.Parse(input);
        Assert.AreEqual(DateTimeOffset.Parse(expectedUtc), start);
        Assert.AreEqual(TimeSpan.Zero, start!.Value.Offset);
        var promotion = SamplePromotion() with { StartsAt = start, EndsAt = start.Value.AddHours(1) };
        var json = JsonSerializer.Serialize(promotion, JsonSerializerOptions.Web);
        var saved = JsonSerializer.Deserialize<WebsitePromotion>(json, JsonSerializerOptions.Web)!;
        Assert.AreEqual(input, PromotionSchedule.Format(saved.StartsAt));
        Assert.AreEqual(promotion, saved);
    }

    [TestMethod]
    public void Promotion_WindowIncludesStartAndExcludesEnd()
    {
        var start = DateTimeOffset.Parse("2027-01-15T20:00:00+02:00");
        var end = start.AddHours(6);
        var promotion = SamplePromotion() with { StartsAt = start, EndsAt = end };
        Assert.AreEqual(PromotionStatus.Scheduled, promotion.StatusAt(start.AddTicks(-1)));
        Assert.IsFalse(promotion.ShowsOn("luister", start.AddTicks(-1)));
        Assert.IsTrue(promotion.ShowsOn("luister", start));
        Assert.IsFalse(promotion.ShowsOn("home", start));
        Assert.IsTrue(promotion.ShowsOn("winkel", end.AddTicks(-1)));
        Assert.IsFalse(promotion.ShowsOn("winkel", end));
        Assert.AreEqual(PromotionStatus.Ended, promotion.StatusAt(end));
        Assert.AreEqual(PromotionStatus.Off, (promotion with { Enabled = false }).StatusAt(start));
        Assert.IsTrue(SamplePromotion().ShowsOn("winkel", end));
    }

    [TestMethod]
    public async Task Promotion_RejectsPartialReversedAndExpiredSchedules()
    {
        var service = CreateService(new RecordingHandler(request =>
        {
            Assert.IsTrue(IsSupabaseGet(request, "/rest/v1/admin_users"));
            return JsonResponse("""[{"email":"admin@example.com"}]""");
        }));
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        var promo = SamplePromotion() with { StartsAt = start, EndsAt = start.AddDays(1) };
        Assert.IsNull(PromotionSchedule.Parse("2027-01-01"));
        Assert.IsNull(PromotionSchedule.Parse("invalid"));
        foreach (var invalid in new[] { promo, promo with { StartsAt = null }, promo with { EndsAt = null },
            promo with { EndsAt = start }, promo with { EndsAt = start.AddHours(-1) } })
        {
            Assert.IsFalse(invalid.ShowsOn("luister"));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.SavePromotionAsync("admin@example.com", invalid, null));
        }
    }

    [TestMethod]
    public void Promotion_OnlyDisplaysOnSelectedLandingPagesWithValidSettings()
    {
        var promo = SamplePromotion();
        Assert.IsTrue(promo.ShowsOn("luister"));
        Assert.IsTrue(promo.ShowsOn("winkel"));
        Assert.IsFalse(promo.ShowsOn("home"));
        Assert.IsFalse(promo.ShowsOn("winkel/afreken"));
        Assert.IsFalse((promo with { Enabled = false }).ShowsOn("luister"));
        Assert.IsFalse((promo with { Luister = false, Winkel = false }).IsValid());
        Assert.IsFalse((promo with { Description = " " }).IsValid());
        Assert.IsFalse((promo with { Id = Guid.Empty }).IsValid());
        Assert.IsTrue((promo with { Link = "https://example.com/offer", DisplayLimit = 0 }).IsValid());
        Assert.IsFalse((promo with { DisplayLimit = -1 }).IsValid());
        Assert.IsFalse((promo with { DisplayLimit = 4 }).IsValid());
    }

    [TestMethod]
    [DataRow("javascript:alert(1)")]
    [DataRow("//example.com")]
    [DataRow("http://example.com")]
    [DataRow("/../admin")]
    [DataRow("")]
    public async Task Promotion_RejectsInvalidLinksWhenReadingAndSaving(string link)
    {
        var service = CreateService(new RecordingHandler(request =>
        {
            Assert.IsTrue(IsSupabaseGet(request, "/rest/v1/admin_users"));
            return JsonResponse("""[{"email":"admin@example.com"}]""");
        }));
        var promo = SamplePromotion() with { Link = link };
        Assert.IsFalse(promo.ShowsOn("luister"));
        Assert.IsFalse((SamplePromotion() with { ImagePath = link }).IsValid());
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.SavePromotionAsync("admin@example.com", promo, null));
    }

    [TestMethod]
    public async Task Promotion_RestrictsEditingAndInactiveDraftsToAdmins()
    {
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users")) return JsonResponse("[]");
            Assert.IsTrue(IsSupabaseGet(request, "/rest/v1/site_settings"));
            return JsonResponse(JsonSerializer.Serialize(new[] { new PromotionSettings(
                SamplePromotion() with { Enabled = false }, DateTimeOffset.UtcNow) }));
        }));
        const string user = "viewer@example.com";
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.GetPromotionSettingsAsync(user));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.SavePromotionAsync(user, SamplePromotion(), null));
        Assert.IsNull(await service.GetActivePromotionAsync("luister"));
    }

    [TestMethod]
    public async Task Promotion_CreatesDisabledByDefaultInvalidatesCacheAndDetectsStaleUpdates()
    {
        const string email = "admin@example.com";
        var revision = DateTimeOffset.Parse("2026-12-27T08:00:00.123456Z");
        PromotionSettings? stored = null;
        var service = CreateService(new RecordingHandler(request =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users"))
                return JsonResponse("""[{"email":"admin@example.com"}]""");
            Assert.AreEqual("/rest/v1/site_settings", request.RequestUri!.AbsolutePath);
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Contains("setting_key=eq.website_promotion", query);
                return JsonResponse(stored is null ? "[]" : JsonSerializer.Serialize(new[] { stored }));
            }
            using var doc = JsonDocument.Parse(request.Content!.ReadAsStream());
            Assert.AreEqual("website_promotion", doc.RootElement.GetProperty("setting_key").GetString());
            var value = doc.RootElement.GetProperty("setting_value").Deserialize<WebsitePromotion>(JsonSerializerOptions.Web)!;
            if (stored is null)
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
            }
            else
            {
                Assert.AreEqual(HttpMethod.Patch, request.Method);
                Assert.Contains("setting_key=eq.website_promotion", query);
                Assert.Contains("updated_at=eq." + revision.ToString("O"), query);
                if (stored.UpdatedAt != revision) return JsonResponse("[]");
            }
            stored = new PromotionSettings(value, stored is null ? revision : revision.AddMinutes(1));
            return JsonResponse(JsonSerializer.Serialize(new[] { stored }));
        }));

        var initial = await service.GetPromotionSettingsAsync(email);
        Assert.IsFalse(initial.Promotion.Enabled);
        Assert.IsNull(initial.UpdatedAt);
        Assert.IsNull(await service.GetActivePromotionAsync("winkel"));
        var promo = SamplePromotion();
        var active = await service.SavePromotionAsync(email, promo, initial.UpdatedAt);
        Assert.IsNotNull(active);
        Assert.AreEqual(promo, await service.GetActivePromotionAsync("winkel"));
        Assert.IsNull(await service.GetActivePromotionAsync("home"));
        var paused = await service.SavePromotionAsync(email, promo with { Enabled = false }, active.UpdatedAt);
        Assert.IsNotNull(paused);
        Assert.IsNull(await service.GetActivePromotionAsync("winkel"));
        Assert.IsNull(await service.SavePromotionAsync(email, promo, active.UpdatedAt));
        Assert.IsFalse((await service.GetPromotionSettingsAsync(email)).Promotion.Enabled);
    }
}
