using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MudBlazor;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class AdminLoadingTests
{
    [TestMethod]
    [DataRow(null, 25)]
    [DataRow(100, 100)]
    public void SubscriberPagingStartsWith25RowsAndPreservesRequestedLargerPages(int? pageSize, int expectedSize)
    {
        var (page, _) = CreatePage();
        var method = typeof(Admin).GetMethod("BuildCurrentSubscriberPageRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var request = (AdminSubscriberPageRequest)method.Invoke(page, [null, pageSize, null, null])!;
        Assert.AreEqual(expectedSize, request.PageSize);
    }

    [TestMethod]
    public async Task AuthorizedInitializationShowsSubscribersWithoutFetchingOtherTabs()
    {
        var (page, service) = CreatePage();

        await InvokeAsync(page, "OnInitializedAsync");
        await SelectTabAsync(page, 0);

        CollectionAssert.AreEqual(new[] { "IsAdminAsync" }, service.Calls.ToArray());
        Assert.IsFalse(Get<bool>(page, "IsLoading"));
        Assert.IsFalse(Get<bool>(page, "SubscriberTableReloadPending"));
    }

    [TestMethod]
    public async Task AccessDeniedDoesNotFetchAdminData()
    {
        var (page, service) = CreatePage();
        service.IsAdmin = false;

        await InvokeAsync(page, "OnInitializedAsync");

        Assert.IsTrue(Get<bool>(page, "IsAccessDenied"));
        CollectionAssert.AreEqual(new[] { "IsAdminAsync" }, service.Calls.ToArray());
    }

    [TestMethod]
    public async Task StoryAndPlaylistTabsSharePendingLoadAndReuseCompletedCatalog()
    {
        var (page, service) = CreatePage();
        var stories = new TaskCompletionSource<IReadOnlyList<AdminStoryRecord>>();
        service.Stories = () => stories.Task;

        var first = SelectTabAsync(page, 1);
        Assert.IsTrue(Get<bool>(page, "IsLoadingStoryCatalog"));
        var second = SelectTabAsync(page, 2);
        Assert.AreEqual(1, service.Count("GetStoriesAsync"));
        Assert.AreEqual(1, service.Count("GetPlaylistsAsync"));
        Assert.AreEqual(0, service.Count("GetAnalyticsAsync"));
        Assert.AreEqual(0, service.Count("GetSubscriberReportsAsync"));

        // Returning to Subscribers must not wait for the catalog request.
        Assert.IsTrue(SelectTabAsync(page, 0).IsCompletedSuccessfully);
        stories.SetResult([]);
        await Task.WhenAll(first, second);
        Assert.IsFalse(Get<bool>(page, "IsLoadingStoryCatalog"));
        await SelectTabAsync(page, 1);
        await SelectTabAsync(page, 2);
        Assert.AreEqual(1, service.Count("GetStoriesAsync"));
        Assert.AreEqual(1, service.Count("GetPlaylistsAsync"));
    }

    [TestMethod]
    public async Task AnalyticsLoadsOnlySelectedSectionAndDoesNotBlockUsageOnPendingReports()
    {
        var (page, service) = CreatePage();
        await SelectTabAsync(page, 10);
        Assert.AreEqual(0, service.Count("GetSubscriberReportsAsync"), "New subscribers should not load the membership ledger.");
        Set(page, "ShowMembershipActivity", true);
        var reports = new TaskCompletionSource<AdminSubscriberReportsSnapshot>();
        service.Reports = () => reports.Task;

        var first = SelectTabAsync(page, 10);
        var second = SelectTabAsync(page, 10);
        Assert.IsTrue(Get<bool>(page, "IsLoadingAnalyticsTab"));
        Assert.AreEqual(0, service.Count("GetAnalyticsAsync"));
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
        Assert.AreEqual(0, service.Count("GetPlaylistsAsync"));
        Assert.AreEqual(1, service.Count("GetSubscriberReportsAsync"));
        Assert.AreEqual((false, false), service.ReportOptions[0]);

        // A slow subscriber report must not hold up another analytics section.
        await SelectAnalyticsPanelAsync(page, 4);
        Assert.IsTrue(Get<bool>(page, "HasLoadedAnalytics"));
        Assert.IsFalse(Get<bool>(page, "IsRefreshingActiveAnalyticsPanel"));
        Assert.IsFalse(Get<bool>(page, "HasLoadedSubscriberReports"));
        Assert.AreEqual(1, service.Count("GetAnalyticsAsync"));
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));

        reports.SetResult(AdminSubscriberReportsSnapshot.Empty);
        await Task.WhenAll(first, second);
        await SelectAnalyticsPanelAsync(page, 4);
        Assert.AreEqual(1, service.Count("GetAnalyticsAsync"));
        await InvokeAsync(page, "RefreshAnalyticsAsync");
        Assert.AreEqual(2, service.Count("GetAnalyticsAsync"));
        Assert.IsTrue(service.UsageRefreshes[^1]);
        Assert.AreEqual(1, service.Count("GetSubscriberReportsAsync"));

        await SelectAnalyticsPanelAsync(page, 2);
        Assert.AreEqual(2, service.Count("GetSubscriberReportsAsync"));
        await InvokeAsync(page, "RefreshAnalyticsAsync");
        Assert.AreEqual(3, service.Count("GetSubscriberReportsAsync"));
        Assert.AreEqual((false, true), service.ReportOptions[^1]);
        Assert.AreEqual(2, service.Count("GetAnalyticsAsync"));
    }

    [TestMethod]
    public async Task StoryAnalyticsUsesItsOwnCompleteStoryList()
    {
        var (page, service) = CreatePage();
        await SelectTabAsync(page, 10);
        await SelectAnalyticsPanelAsync(page, 4);
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
        await SelectAnalyticsPanelAsync(page, 5);
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
        Assert.AreEqual(0, service.Count("GetPlaylistsAsync"));
        Assert.AreEqual(2, service.Count("GetAnalyticsAsync"));
        await SelectAnalyticsPanelAsync(page, 5);
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
    }

    [TestMethod]
    public async Task FailedSubscriberAnalyticsRefreshKeepsPreviousDataAndAllowsManualRetry()
    {
        var (page, service) = CreatePage();
        Set(page, "ShowMembershipActivity", true);
        var snapshot = AdminSubscriberReportsSnapshot.Empty with
        {
            MembershipStats = [new AdminMembershipStatsMetric("today", 5, 0)]
        };
        service.Reports = () => Task.FromResult(snapshot);
        await SelectTabAsync(page, 10);
        service.Reports = () => Task.FromException<AdminSubscriberReportsSnapshot>(new HttpRequestException("Test failure"));

        await InvokeAsync(page, "RefreshAnalyticsAsync");

        Assert.AreSame(snapshot, Get<AdminSubscriberReportsSnapshot>(page, "SubscriberReports"));
        Assert.IsTrue(Get<bool>(page, "HasLoadedSubscriberReports"));
        Assert.IsTrue(Get<bool>(page, "SubscriberReportsLoadFailed"));
        Assert.IsFalse(Get<bool>(page, "IsRefreshingActiveAnalyticsPanel"));

        service.Reports = () => Task.FromResult(snapshot);
        await InvokeAsync(page, "RefreshAnalyticsAsync");
        Assert.IsFalse(Get<bool>(page, "SubscriberReportsLoadFailed"));
        Assert.IsTrue(service.ReportOptions[^1].ForceRefresh);
    }

    [TestMethod]
    public async Task FailedCatalogLoadCanRetryWithoutRefetchingSuccessfulPlaylistLoad()
    {
        var (page, service) = CreatePage();
        service.Stories = () => Task.FromException<IReadOnlyList<AdminStoryRecord>>(new HttpRequestException("Test failure"));

        await SelectTabAsync(page, 1);
        Assert.IsFalse(Get<bool>(page, "HasLoadedStories"));
        Assert.IsFalse(Get<bool>(page, "IsLoadingStoryCatalog"));
        service.Stories = () => Task.FromResult<IReadOnlyList<AdminStoryRecord>>([]);
        await SelectTabAsync(page, 1);

        Assert.IsTrue(Get<bool>(page, "HasLoadedStories"));
        Assert.AreEqual(2, service.Count("GetStoriesAsync"));
        Assert.AreEqual(1, service.Count("GetPlaylistsAsync"));
    }

    [TestMethod]
    public async Task FailedAnalyticsReportsCanRetryOnNextVisit()
    {
        var (page, service) = CreatePage();
        Set(page, "ShowMembershipActivity", true);
        service.Reports = () => Task.FromException<AdminSubscriberReportsSnapshot>(new HttpRequestException("Test failure"));

        await SelectTabAsync(page, 10);
        Assert.IsFalse(Get<bool>(page, "HasLoadedSubscriberReports"));
        Assert.IsFalse(Get<bool>(page, "IsLoadingAnalyticsTab"));
        service.Reports = () => Task.FromResult(AdminSubscriberReportsSnapshot.Empty);
        await SelectTabAsync(page, 10);

        Assert.IsTrue(Get<bool>(page, "HasLoadedSubscriberReports"));
        Assert.AreEqual(2, service.Count("GetSubscriberReportsAsync"));
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
    }

    [TestMethod]
    public async Task FailedUsageAnalyticsCanRetryOnNextVisitWithoutReloadingThePage()
    {
        var (page, service) = CreatePage();
        Set(page, "ShowMembershipActivity", true);
        service.Analytics = () => Task.FromException<AdminAnalyticsSnapshot>(new HttpRequestException("Test failure"));

        await SelectTabAsync(page, 10);
        await SelectAnalyticsPanelAsync(page, 4);

        Assert.IsFalse(Get<bool>(page, "HasLoadedAnalytics"));
        Assert.IsTrue(Get<bool>(page, "AnalyticsLoadFailed"));
        Assert.IsFalse(Get<bool>(page, "IsLoadingUsageAnalytics"));
        Assert.IsFalse(Get<bool>(page, "IsLoadingAnalyticsTab"));
        Assert.IsFalse(Get<bool>(page, "IsRefreshingAnalytics"));
        Assert.IsTrue(Get<bool>(page, "HasLoadedSubscriberReports"));

        var snapshot = AdminAnalyticsSnapshot.Empty with
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            StorySummary = AdminAnalyticsSnapshot.Empty.StorySummary with { TotalViews = 5 }
        };
        service.Analytics = () => Task.FromResult(snapshot);
        await SelectTabAsync(page, 0);
        await SelectTabAsync(page, 10);

        Assert.AreSame(snapshot, Get<AdminAnalyticsSnapshot>(page, "Analytics"));
        Assert.IsTrue(Get<bool>(page, "HasLoadedAnalytics"));
        Assert.IsTrue(Get<bool>(page, "HasAnalyticsData"));
        Assert.IsFalse(Get<bool>(page, "AnalyticsLoadFailed"));
        Assert.AreEqual(2, service.Count("GetAnalyticsAsync"));
        Assert.AreEqual(0, service.Count("GetStoriesAsync"));
    }

    [TestMethod]
    public async Task FailedUsageAnalyticsRefreshPreservesPreviouslyLoadedData()
    {
        var (page, service) = CreatePage();
        var snapshot = AdminAnalyticsSnapshot.Empty with
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            StorySummary = AdminAnalyticsSnapshot.Empty.StorySummary with { TotalViews = 5 }
        };
        service.Analytics = () => Task.FromResult(snapshot);
        await SelectTabAsync(page, 10);
        await SelectAnalyticsPanelAsync(page, 4);
        service.Analytics = () => Task.FromException<AdminAnalyticsSnapshot>(new TaskCanceledException("Test timeout"));

        await InvokeAsync(page, "RefreshAnalyticsAsync");

        Assert.AreSame(snapshot, Get<AdminAnalyticsSnapshot>(page, "Analytics"));
        Assert.IsTrue(Get<bool>(page, "HasAnalyticsData"));
        Assert.IsTrue(Get<bool>(page, "AnalyticsLoadFailed"));
        Assert.IsFalse(Get<bool>(page, "HasLoadedAnalytics"));
        Assert.IsFalse(Get<bool>(page, "IsRefreshingAnalytics"));
        Assert.IsFalse(Get<bool>(page, "IsRefreshingSubscriberReports"));
    }

    [TestMethod]
    public async Task UsageAnalyticsRemainsLoadingUntilItsRequestCompletes()
    {
        var (page, service) = CreatePage();
        Assert.IsTrue(Get<bool>(page, "IsLoadingUsageAnalytics"),
            "Usage must not show an empty result before its first request has completed.");
        var analytics = new TaskCompletionSource<AdminAnalyticsSnapshot>();
        service.Analytics = () => analytics.Task;

        var load = SelectAnalyticsPanelAsync(page, 4);

        Assert.IsTrue(Get<bool>(page, "IsLoadingAnalyticsTab"));
        Assert.IsTrue(Get<bool>(page, "IsLoadingUsageAnalytics"));
        Assert.IsFalse(Get<bool>(page, "HasLoadedAnalytics"));
        analytics.SetResult(AdminAnalyticsSnapshot.Empty with { GeneratedAt = DateTimeOffset.UtcNow });
        await load;

        Assert.IsFalse(Get<bool>(page, "IsLoadingAnalyticsTab"));
        Assert.IsFalse(Get<bool>(page, "IsLoadingUsageAnalytics"));
        Assert.IsTrue(Get<bool>(page, "HasLoadedAnalytics"));
        Assert.IsFalse(Get<bool>(page, "AnalyticsLoadFailed"));
        Assert.IsFalse(Get<bool>(page, "HasAnalyticsData"));
        await SelectTabAsync(page, 10);
        Assert.AreEqual(1, service.Count("GetAnalyticsAsync"));
    }

    [TestMethod]
    public async Task SwitchingAnalyticsPanelsKeepsEachResultEvenWhenTheEarlierRequestFinishesLast()
    {
        var (page, service) = CreatePage();
        await SelectTabAsync(page, 10);
        var awards = new TaskCompletionSource<AdminAnalyticsSnapshot>();
        service.Analytics = () => awards.Task;
        var first = SelectAnalyticsPanelAsync(page, 3);

        var blog = AdminAnalyticsSnapshot.Empty with { GeneratedAt = DateTimeOffset.UtcNow };
        service.Analytics = () => Task.FromResult(blog);
        await SelectAnalyticsPanelAsync(page, 7);
        var awarded = AdminAnalyticsSnapshot.Empty with { AwardSummary = new(10, 1, 4, 2, null) };
        awards.SetResult(awarded);
        await first;

        Assert.AreSame(blog, Get<AdminAnalyticsSnapshot>(page, "Analytics"));
        await SelectAnalyticsPanelAsync(page, 3);
        Assert.AreSame(awarded, Get<AdminAnalyticsSnapshot>(page, "Analytics"));
        CollectionAssert.AreEqual(new[] { AdminActivityPanel.Awards, AdminActivityPanel.Blog }, service.ActivityPanels.ToArray());
    }

    private static (Admin Page, AdminServiceProxy Service) CreatePage()
    {
        var service = DispatchProxy.Create<IAdminManagementService, AdminServiceProxy>();
        var page = new Admin();
        Set(page, "AdminManagementService", service);
        Set(page, "Logger", NullLogger<Admin>.Instance);
        Set(page, "Snackbar", DispatchProxy.Create<ISnackbar, NoopSnackbarProxy>());
        Set(page, "AuthenticationStateProvider", new AdminAuthStateProvider());
        Set(page, "NavigationManager", new TestNavigationManager());
        Set(page, "CurrentAdminEmail", "admin@example.test");
        return (page, (AdminServiceProxy)service);
    }

    private static Task SelectAnalyticsPanelAsync(Admin page, int index)
    {
        typeof(Admin).GetField("_activeAnalyticsTabIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, index);
        return InvokeAsync(page, "EnsureActiveAnalyticsPanelDataAsync");
    }

    private static Task SelectTabAsync(Admin page, int index)
    {
        typeof(Admin).GetField("_activeAdminTabIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, index);
        return InvokeAsync(page, "EnsureActiveAdminTabDataAsync");
    }

    private static Task InvokeAsync(Admin page, string method) =>
        (Task)typeof(Admin).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null)!;

    private static T Get<T>(Admin page, string name) =>
        (T)(typeof(Admin).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page)
            ?? typeof(Admin).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page))!;

    private static void Set(Admin page, string name, object value) =>
        typeof(Admin).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    public class AdminServiceProxy : DispatchProxy
    {
        public List<string> Calls { get; } = [];
        public bool IsAdmin { get; set; } = true;
        public Func<Task<IReadOnlyList<AdminStoryRecord>>> Stories { get; set; } = () => Task.FromResult<IReadOnlyList<AdminStoryRecord>>([]);
        public Func<Task<AdminSubscriberReportsSnapshot>> Reports { get; set; } = () => Task.FromResult(AdminSubscriberReportsSnapshot.Empty);
        public Func<Task<AdminAnalyticsSnapshot>> Analytics { get; set; } = () => Task.FromResult(AdminAnalyticsSnapshot.Empty);
        public List<AdminActivityPanel> ActivityPanels { get; } = [];
        public List<bool> UsageRefreshes { get; } = [];
        public List<(bool IncludeEngagement, bool ForceRefresh)> ReportOptions { get; } = [];
        public int Count(string method) => Calls.Count(call => call == method);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add(targetMethod!.Name);
            if (targetMethod.Name == "GetAnalyticsAsync")
            {
                UsageRefreshes.Add((bool)args![2]!);
                ActivityPanels.Add((AdminActivityPanel)args[3]!);
            }
            if (targetMethod.Name == "GetSubscriberReportsAsync") ReportOptions.Add(((bool)args![2]!, (bool)args[3]!));
            return targetMethod.Name switch
            {
                "IsAdminAsync" => Task.FromResult(IsAdmin),
                "GetStoriesAsync" => Stories(),
                "GetPlaylistsAsync" => Task.FromResult<IReadOnlyList<AdminPlaylistRecord>>([]),
                "GetAnalyticsAsync" => Analytics(),
                "GetSubscriberReportsAsync" => Reports(),
                _ => throw new InvalidOperationException($"Unexpected service call: {targetMethod.Name}")
            };
        }
    }

    public class NoopSnackbarProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }

    private sealed class AdminAuthStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(
            new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Email, "admin@example.test")], "Test"))));
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://example.test/", "https://example.test/admin");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Unexpected navigation");
        protected override void SetNavigationLockState(bool value) { }
    }
}
