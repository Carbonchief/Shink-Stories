using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

public partial class SupabaseAdminManagementSelfServiceTests
{
    [TestMethod]
    public async Task SiteVisitorsChecksAccessEvenOnCacheHitsAndRefreshesAllQueries()
    {
        bool authorized = true;
        var reads = 0;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PostHog:QueryApiKey"] = "test-only",
            ["PostHog:QueryHostUrl"] = "https://query.example.test",
            ["PostHog:QueryProjectId"] = "143269"
        }).Build();
        var service = CreateService(new AnalyticsAsyncHandler(async (request, ct) =>
        {
            if (IsSupabaseGet(request, "/rest/v1/admin_users")) return JsonResponse(authorized ? """[{"email":"admin@example.com"}]""" : "[]");
            Assert.AreEqual("/api/projects/143269/query/", request.RequestUri?.AbsolutePath);
            Assert.AreEqual("test-only", request.Headers.Authorization?.Parameter);
            Interlocked.Increment(ref reads);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            string sql = body.RootElement.GetProperty("query").GetProperty("query").GetString()!;
            StringAssert.Contains(sql, "2026-10-31 22:00:00");
            StringAssert.Contains(sql, "2026-11-30 22:00:00");
            StringAssert.Contains(sql, "production_qa");
            if (body.RootElement.GetProperty("name").GetString() == "Admin visitor membership")
            {
                StringAssert.Contains(sql, "GROUP BY person_id");
                return JsonResponse("""{"results":[]}""");
            }
            return JsonResponse(body.RootElement.GetProperty("name").GetString() == "Admin website traffic"
                ? """{"results":[["total","all",2,3],["page","/",2,3],["date","2026-11-01",2,3]]}"""
                : """{"results":[["total","all",2,1,0,0,1],["landing","/",2,1,0,0,1]]}""");
        }), postHogConfiguration: configuration);
        var from = new DateOnly(2026, 11, 1);
        var through = new DateOnly(2026, 11, 30);
        var result = await service.GetSiteVisitorsAsync("admin@example.com", from, through);
        Assert.IsNotNull(result);
        Assert.AreEqual(new SiteTraffic(2, 3), result.Trend[from]);
        Assert.AreEqual(new SiteVisitOutcomes(2, 1, 0, 0, 1), result.Landings["/"]);
        Assert.AreSame(result, await service.GetSiteVisitorsAsync("admin@example.com", from, through));
        Assert.AreEqual(new VisitorMembership(0, 0, 2), result.Membership);
        Assert.AreEqual(3, reads);
        await service.GetSiteVisitorsAsync("admin@example.com", from, through, forceRefresh: true);
        authorized = false;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.GetSiteVisitorsAsync("admin@example.com", from, through));
        Assert.AreEqual(6, reads);
    }

    [TestMethod]
    public void SiteVisitorsDistinguishesEmptyTrafficFromIncompleteResults()
    {
        var period = new AdminAnalyticsPeriod(new(2026, 11, 1), new(2026, 11, 1));
        Assert.AreEqual(0L, PostHogAdminAnalytics.ParseVisitors(period, [], []).Outcomes.Visits);
        var missingBreakdown = JsonSerializer.Deserialize<JsonElement[][]>("""[["total","all",12,4,2,1,5]]""")!;
        Assert.ThrowsExactly<JsonException>(() => PostHogAdminAnalytics.ParseVisitors(period, [], missingBreakdown));
    }
}
