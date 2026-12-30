using System.Runtime.CompilerServices;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public class AdminAnalyticsSourceTests
{
    [TestMethod]
    [DataRow("AdminCancellationSurveyResponseRecord")]
    [DataRow("AdminSalesRevenueDetailRecord")]
    [DataRow("AdminRecoveredRevenueDetailRecord")]
    [DataRow("AdminAnalyticsStoryDetailRecord")]
    [DataRow("AdminAnalyticsTopCharacterRecord")]
    [DataRow("AdminAnalyticsResourceDownloadItemRecord")]
    [DataRow("AdminAnalyticsBlogVisitPageRecord")]
    public void DetailTablesRenderOnePageAndExposeTheRest(string recordType)
    {
        var markup = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var start = markup.IndexOf($"<MudTable T=\"{recordType}\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start);
        var table = markup[start..markup.IndexOf("</MudTable>", start, StringComparison.Ordinal)];
        StringAssert.Contains(table, "RowsPerPage=\"25\"");
        StringAssert.Contains(table, "<PagerContent>");
        StringAssert.Contains(table, "<MudTablePager");
    }

    [TestMethod]
    public void AnalyticsTabShowsSubscriberAnalyticsAndLoadsSubscriberReports()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));

        StringAssert.Contains(admin, "admin-subscriber-analytics-section");
        StringAssert.Contains(admin, "SubscriberReports.MembershipStats");
        StringAssert.Contains(admin, "GetAccessFilteredSubscriberMetric(\"today\")");
        StringAssert.Contains(admin, "GetAccessFilteredSubscriberMetric(\"this_month\")");
        StringAssert.Contains(admin, "GetAccessFilteredSubscriberMetric(\"this_year\")");
        StringAssert.Contains(admin, "Cancellations");
        StringAssert.Contains(admin, "New subscribers today");
        StringAssert.Contains(admin, "Cancelled subscriptions");
        StringAssert.Contains(admin, "AdminManagementService.GetSubscriberReportsAsync");
        StringAssert.Contains(admin, "admin-analytics-tabs");
        StringAssert.Contains(admin, "@T(\"Inkomste\", \"Revenue\")");
        StringAssert.Contains(admin, "@T(\"Gebruik\", \"Usage\")");
        StringAssert.Contains(admin, "SubscriberAdminView.AllSubscribers");
        StringAssert.Contains(admin, "admin-subscriber-analytics-summary-layout");
        StringAssert.Contains(admin, "admin-subscriber-analytics-cards");
        StringAssert.Contains(admin, "SelectedSubscriberDrilldownPeriod");
        StringAssert.Contains(admin, "FilteredSubscriberMembershipDetails");
        StringAssert.Contains(admin, "IsSubscriberMembershipDetailInSelectedPeriod");
        StringAssert.Contains(admin, "SetSubscriberDrilldownPeriod");
        StringAssert.Contains(admin, "admin-subscriber-access-toggle");
        StringAssert.Contains(admin, "SetSubscriberAccessFilter");
        StringAssert.Contains(admin, "GetSubscriberAccessFilterButtonClass");
        StringAssert.Contains(admin, "ChartType=\"ChartType.Line\"");
        StringAssert.Contains(admin, "ChartSeries=\"SubscriberTrendChartSeries\"");
        StringAssert.Contains(admin, "ChartLabels=\"SubscriberTrendChartLabels\"");
        StringAssert.Contains(admin, "Items=\"FilteredSubscriberMembershipDetails\"");
        StringAssert.Contains(admin, "@T(\"Intekenaar detail\", \"Subscriber detail\")");
        StringAssert.Contains(admin, "id=\"subscriber-detail-period\"");
        StringAssert.Contains(admin, "SelectedSubscriberAccessFilter");
        StringAssert.Contains(admin, "DoesSubscriberMembershipDetailMatchAccessFilter");
        StringAssert.Contains(admin, "@T(\"Aangesluit op\", \"Joined On\")");
        StringAssert.Contains(admin, "record => GetSubscriberMembershipDetailSubscribedAtSortKey(record)");
        StringAssert.Contains(admin, "detail.SubscribedAt.ToUniversalTime().Ticks");
        Assert.IsFalse(admin.Contains("SortBy=\"new Func<AdminSubscriberMembershipDetailRecord, object?>(record => record.SubscribedAt)\"", StringComparison.Ordinal));
        StringAssert.Contains(admin, "@T(\"Alle\", \"All\")");
        StringAssert.Contains(admin, "@T(\"Gratis\", \"Free\")");
        StringAssert.Contains(admin, "@T(\"Betaal\", \"Paid\")");
        StringAssert.Contains(admin, "BuildSubscriberDrilldownPeriodSummary()");
        StringAssert.Contains(admin, "BuildSubscriberDrilldownOptionLabel(metric)");
        StringAssert.Contains(admin, "CurrentTierDistributionMetrics");
        StringAssert.Contains(admin, "ChartSeries=\"ActiveMembersPerLevelChartSeries\"");
        Assert.IsFalse(admin.Contains("SelectedTierDistributionPeriod", StringComparison.Ordinal));
        Assert.IsFalse(admin.Contains("SetTierDistributionPeriod", StringComparison.Ordinal));
        Assert.IsFalse(admin.Contains("tier-distribution-period", StringComparison.Ordinal));
        Assert.IsFalse(admin.Contains("admin-subscriber-analytics-table", StringComparison.Ordinal));
        StringAssert.Contains(service, "AdminSubscriberMembershipDetailRecord");
        StringAssert.Contains(service, "MembershipDetails");
        StringAssert.Contains(service, "AdminTierDistributionMetric");
        StringAssert.Contains(service, "PeriodKey");

        var subscriberViewsStart = admin.IndexOf("private IReadOnlyList<SubscriberAdminView> SubscriberViews", StringComparison.Ordinal);
        Assert.AreNotEqual(-1, subscriberViewsStart);
        var subscriberViewsEnd = admin.IndexOf("];", subscriberViewsStart, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, subscriberViewsEnd);
        var subscriberViewsBlock = admin[subscriberViewsStart..(subscriberViewsEnd + 2)];
        Assert.IsFalse(subscriberViewsBlock.Contains("SubscriberAdminView.MembershipStats", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SubscriberGridJoinedOnColumnSortsBySubscriberCreatedAt()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "SupabaseAdminManagementService.cs"));
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20260610_admin_subscribers_page_stable_joined_on_order.sql"));

        StringAssert.Contains(admin, "<MudTableSortLabel T=\"AdminSubscriberRecord\" SortLabel=\"created_at\">");
        StringAssert.Contains(admin, "<MudTd DataLabel='@T(\"Aangesluit op\", \"Joined On\")'>@FormatAdminDate(context.CreatedAt)</MudTd>");
        Assert.IsFalse(admin.Contains("<MudTableSortLabel T=\"AdminSubscriberRecord\" SortLabel=\"subscribed_at\">", StringComparison.Ordinal));

        StringAssert.Contains(service, "\"created_at\" => \"created_at\"");
        StringAssert.Contains(service, "pageItems = SortSubscriberPageItems(pageItems, request.SortLabel, request.SortDescending);");
        StringAssert.Contains(service, "\"created_at\" when sortDescending => items");
        StringAssert.Contains(service, ".OrderByDescending(item => item.CreatedAt)");
        StringAssert.Contains(service, ".OrderBy(item => item.CreatedAt)");
        StringAssert.Contains(migration, "when 'created_at' then 'created_at'");
        StringAssert.Contains(migration, "row_number() over (");
        StringAssert.Contains(migration, "case when n.sort_label = 'created_at' and not n.sort_desc then b.created_at end asc nulls last");
        StringAssert.Contains(migration, "case when n.sort_label = 'created_at' and n.sort_desc then b.created_at end desc nulls last");
        StringAssert.Contains(migration, "order by o.row_order");
    }

    [TestMethod]
    public void SubscriberTierPieChartShowsCurrentActiveSystemTierDistribution()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "SupabaseAdminManagementService.cs"));

        StringAssert.Contains(service, "FetchRowsPagedAsync<SubscriptionRow>");
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20261121130000_admin_panel_analytics.sql"));
        StringAssert.Contains(migration, "get_admin_report_inputs");
        StringAssert.Contains(migration, "from public.subscriptions");
        StringAssert.Contains(service, "&order=subscribed_at.desc,subscription_id.asc");
        StringAssert.Contains(service, "IsCurrentSystemTierDistributionSubscription(subscription, nowUtc)");
        StringAssert.Contains(service, "ActiveMembersPerLevel = BuildTierDistributionMetrics(subscriptions, tierDetails)");
        StringAssert.Contains(admin, "@T(\"Aktiewe intekeninge en persentasie per intekenvlak.\", \"Active subscriptions and percentage by subscription tier.\")");
        StringAssert.Contains(admin, "@T(\"Aktiewe intekeninge\", \"Active subscriptions\")");
        StringAssert.Contains(admin, "string.Equals(metric.PeriodKey, \"all_time\", StringComparison.OrdinalIgnoreCase)");
        Assert.IsFalse(admin.Contains("id=\"tier-distribution-period\"", StringComparison.Ordinal));

        var tierDistributionStart = service.IndexOf("private static IReadOnlyList<AdminTierDistributionMetric> BuildTierDistributionMetrics(", StringComparison.Ordinal);
        Assert.AreNotEqual(-1, tierDistributionStart);
        var tierDistributionEnd = service.IndexOf("private static IReadOnlyList<AdminTierDistributionMetric> BuildTierDistributionMetricsForPeriod(", tierDistributionStart, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, tierDistributionEnd);
        var tierDistributionBlock = service[tierDistributionStart..tierDistributionEnd];

        Assert.IsFalse(tierDistributionBlock.Contains("wordPressSubscriberReports.ActiveMembersPerLevel", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("SelectEffectiveTierDistributionSubscriptions", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("GetTierDistributionRank", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("GetFirstSubscriberSignupSubscriptions", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("SubscriberPeriod.Today", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("SubscriberPeriod.ThisMonth", StringComparison.Ordinal));
        Assert.IsFalse(tierDistributionBlock.Contains("SubscriberPeriod.ThisYear", StringComparison.Ordinal));

        var activeSystemStart = service.IndexOf("private static bool IsCurrentSystemTierDistributionSubscription(", StringComparison.Ordinal);
        Assert.AreNotEqual(-1, activeSystemStart);
        var activeSystemEnd = service.IndexOf("private static IReadOnlyList<AdminTierDistributionMetric> BuildTierDistributionMetricsForPeriod(", activeSystemStart, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, activeSystemEnd);
        var activeSystemBlock = service[activeSystemStart..activeSystemEnd];
        StringAssert.Contains(activeSystemBlock, "IsActiveSubscription(subscription, nowUtc)");
        StringAssert.Contains(activeSystemBlock, "wordpress_pmpro");
        StringAssert.Contains(activeSystemBlock, "admin_override");
        StringAssert.Contains(activeSystemBlock, "subscription.NextRenewalAt is not null");
    }

    [TestMethod]
    public void RevenueMrrCardsExposeHelpfulTooltips()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var css = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor.css"));

        StringAssert.Contains(admin, "class=\"admin-analytics-label-row\"");
        StringAssert.Contains(admin, "class=\"admin-info-icon-button\"");
        StringAssert.Contains(admin, "data-tooltip='@T(");
        StringAssert.Contains(admin, "fa-circle-info");
        StringAssert.Contains(admin, "@T(\"Meer oor totale MRR\", \"More about total MRR\")");
        StringAssert.Contains(admin, "@T(\"Meer oor maandelikse MRR\", \"More about monthly MRR\")");
        StringAssert.Contains(admin, "@T(\"Meer oor jaarplan MRR\", \"More about yearly plan MRR\")");
        StringAssert.Contains(admin, "Estimated monthly recurring revenue from all recurring plans.");
        StringAssert.Contains(admin, "Monthly recurring revenue from monthly plans only.");
        StringAssert.Contains(admin, "Recurring revenue from yearly plans, shown as a monthly value.");
        StringAssert.Contains(css, ".admin-analytics-label-row");
        StringAssert.Contains(css, ".admin-info-icon-button");
        StringAssert.Contains(css, "content: attr(data-tooltip);");
        StringAssert.Contains(css, ".admin-info-icon-button:hover::after");
    }

    [TestMethod]
    public void SubscriberClearFiltersAlsoClearsSearchState()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        StringAssert.Contains(admin, "Disabled=\"@(!HasClearableSubscriberFilters)\"");
        StringAssert.Contains(admin, "private bool HasClearableSubscriberFilters =>");
        StringAssert.Contains(admin, "HasActiveSubscriberColumnFilters ||");
        StringAssert.Contains(admin, "!string.IsNullOrWhiteSpace(SubscriberSearch)");

        var clearStart = admin.IndexOf("private async Task ClearSubscriberColumnFiltersAsync()", StringComparison.Ordinal);
        Assert.AreNotEqual(-1, clearStart);
        var clearEnd = admin.IndexOf("private async Task ApplyStoryTitleFilter()", clearStart, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, clearEnd);
        var clearBlock = admin[clearStart..clearEnd];

        StringAssert.Contains(clearBlock, "SubscriberSearch = string.Empty;");
        StringAssert.Contains(clearBlock, "LastAppliedSubscriberSearch = string.Empty;");
        StringAssert.Contains(clearBlock, "SubscriberColumnFilters.Clear();");
        StringAssert.Contains(clearBlock, "await RefreshSubscribersAsync(resetToFirstPage: true);");
    }

    [TestMethod]
    public void AnalyticsTabShowsRevenueAnalytics()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));

        StringAssert.Contains(admin, "admin-revenue-analytics-section");
        StringAssert.Contains(admin, "GetSubscriberSalesMetric(RevenuePeriodCurrentDay)");
        StringAssert.Contains(admin, "GetSubscriberSalesMetric(RevenuePeriodCurrentMonth)");
        StringAssert.Contains(admin, "GetSubscriberSalesMetric(RevenuePeriodCurrentYear)");
        StringAssert.Contains(admin, "GetSubscriberSalesMetric(RevenuePeriodCurrentWeek)");
        StringAssert.Contains(admin, "SelectedRevenueDrilldownPeriod");
        StringAssert.Contains(admin, "@T(\"Huidige dag\", \"Current day\")");
        StringAssert.Contains(admin, "@T(\"Huidige week\", \"Current week\")");
        StringAssert.Contains(admin, "@T(\"Huidige maand\", \"Current month\")");
        StringAssert.Contains(admin, "@T(\"Huidige jaar\", \"Current year\")");
        StringAssert.Contains(admin, "RevenuePeriodCurrentDay");
        StringAssert.Contains(admin, "RevenuePeriodCurrentWeek");
        StringAssert.Contains(admin, "RevenuePeriodCurrentMonth");
        StringAssert.Contains(admin, "RevenuePeriodCurrentYear");
        StringAssert.Contains(admin, "revenueDetails.Sales");
        StringAssert.Contains(admin, "revenueDetails.Recoveries");
        StringAssert.Contains(admin, "var revenueDetails = GetRevenueDetails();");
        StringAssert.Contains(admin, "SetRevenueDrilldownPeriod");
        StringAssert.Contains(admin, "revenueDetails.ForProvider(\"payfast\")");
        StringAssert.Contains(admin, "revenueDetails.ForProvider(\"paystack\")");
        StringAssert.Contains(admin, "appleSales.RevenueZar");
        StringAssert.Contains(admin, "googlePlaySales.RevenueZar");
        StringAssert.Contains(admin, "iOS · App Store");
        StringAssert.Contains(admin, "Android · Google Play");
        StringAssert.Contains(admin, "@T(\"Planwaarde\", \"Plan value\")");
        StringAssert.Contains(admin, "IsRevenueDetailProvider");
        StringAssert.Contains(admin, "Items=\"revenueDetails.Sales\"");
        StringAssert.Contains(admin, "Items=\"revenueDetails.Recoveries\"");
        StringAssert.Contains(admin, "@T(\"Verkope detail\", \"Sales detail\")");
        StringAssert.Contains(admin, "@T(\"Herwinde inkomste detail\", \"Recovered revenue detail\")");
        StringAssert.Contains(admin, "@T(\"Volgende betaling\", \"Next payment\")");
        StringAssert.Contains(admin, "RevenueZar");
        StringAssert.Contains(admin, "RecurringRevenue");
        StringAssert.Contains(admin, "@T(\"Maandelikse MRR\", \"Monthly MRR\")");
        StringAssert.Contains(admin, "@T(\"Jaarplan MRR\", \"Yearly plan MRR\")");
        StringAssert.Contains(admin, "@T(\"Werklike MRR\", \"Actual MRR\")");
        StringAssert.Contains(admin, "SalesCount");
        StringAssert.Contains(admin, "RecoveredRevenueZar");
        StringAssert.Contains(service, "AdminRecurringRevenueMetric");
        StringAssert.Contains(service, "AdminSalesRevenueDetailRecord");
        StringAssert.Contains(service, "AdminRecoveredRevenueDetailRecord");
        StringAssert.Contains(service, "SalesDetails");
        StringAssert.Contains(service, "RecoveredRevenueDetails");
    }

    [TestMethod]
    public void AnalyticsTabShowsCancellationSurveyAnalytics()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));

        StringAssert.Contains(admin, "@T(\"Kansellasies\", \"Cancellations\")");
        StringAssert.Contains(admin, "admin-cancellation-analytics-section");
        StringAssert.Contains(admin, "CancellationSurveyOverview");
        StringAssert.Contains(admin, "CancellationSurveyReasons");
        StringAssert.Contains(admin, "CancellationSurveyResponses");
        StringAssert.Contains(admin, "@T(\"Responskoers\", \"Response rate\")");
        StringAssert.Contains(admin, "@T(\"Top rede\", \"Top reason\")");
        StringAssert.Contains(admin, "@T(\"Rede uiteensetting\", \"Reason breakdown\")");
        StringAssert.Contains(admin, "@T(\"Onlangse antwoorde\", \"Recent responses\")");
        StringAssert.Contains(admin, "Items=\"CancellationSurveyResponses\"");
        StringAssert.Contains(service, "CancellationSurveyOverview");
        StringAssert.Contains(service, "AdminCancellationSurveyOverview");
        StringAssert.Contains(service, "AdminCancellationSurveyReasonMetric");
        StringAssert.Contains(service, "AdminCancellationSurveyResponseRecord");
    }

    [TestMethod]
    public void StoryAnalyticsTabShowsStoryDrilldown()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20260505_admin_story_analytics_drilldown.sql"));

        StringAssert.Contains(admin, "SelectedAnalyticsStorySlug");
        StringAssert.Contains(admin, "SelectedAnalyticsStory");
        StringAssert.Contains(admin, "<MudTabPanel Text='@T(\"Stories\", \"Stories\")'>");
        StringAssert.Contains(admin, "@T(\"Storie statistieke\", \"Story stats\")");
        StringAssert.Contains(admin, "@T(\"Storie detail\", \"Story detail\")");
        Assert.IsTrue(
            admin.IndexOf("<MudTabPanel Text='@T(\"Gebruik\", \"Usage\")'>", StringComparison.Ordinal) <
            admin.IndexOf("@T(\"Storie statistieke\", \"Story stats\")", StringComparison.Ordinal),
            "Story stats should render outside the Usage analytics tab.");
        Assert.IsTrue(
            admin.IndexOf("<MudTabPanel Text='@T(\"Stories\", \"Stories\")'>", admin.IndexOf("<MudTabPanel Text='@T(\"Gebruik\", \"Usage\")'>", StringComparison.Ordinal), StringComparison.Ordinal) <
            admin.IndexOf("@T(\"Storie statistieke\", \"Story stats\")", StringComparison.Ordinal),
            "Story stats should render in the analytics Stories tab.");
        StringAssert.Contains(admin, "StoryStatsSearch");
        StringAssert.Contains(admin, "SelectedStoryStatsQuickDatePeriod");
        StringAssert.Contains(admin, "id=\"story-stats-quick-date\"");
        StringAssert.Contains(admin, "OnStoryStatsQuickDateChanged");
        StringAssert.Contains(admin, "ApplyStoryStatsQuickDatePeriod");
        StringAssert.Contains(admin, "StoryStatsQuickDateLast7");
        StringAssert.Contains(admin, "StoryStatsQuickDateLast30");
        StringAssert.Contains(admin, "StoryStatsFromDate");
        StringAssert.Contains(admin, "StoryStatsToDate");
        StringAssert.Contains(admin, "FilteredAnalyticsStoryDetails");
        StringAssert.Contains(admin, "DoesAnalyticsStoryMatchDateFilters");
        StringAssert.Contains(admin, "Immediate=\"true\"");
        StringAssert.Contains(admin, "Items=\"FilteredAnalyticsStoryDetails\"");
        Assert.IsFalse(admin.Contains("Items=\"Analytics.TopStories\"", StringComparison.Ordinal));
        StringAssert.Contains(admin, "SelectedUsageActivityPeriod");
        StringAssert.Contains(admin, "UsageActivityPeriodToday");
        StringAssert.Contains(admin, "UsageActivityPeriodYesterday");
        StringAssert.Contains(admin, "UsageActivityPeriodLast7");
        StringAssert.Contains(admin, "UsageActivityPeriodLast30");
        StringAssert.Contains(admin, "UsageActivityChartSeries");
        StringAssert.Contains(admin, "UsageActivityChartLabels");
        StringAssert.Contains(admin, "ChartType=\"ChartType.Line\"");
        StringAssert.Contains(admin, "@T(\"Gebruik oor tyd\", \"Usage over time\")");
        StringAssert.Contains(admin, "@T(\"Karakter statistieke\", \"Character stats\")");
        StringAssert.Contains(admin, "CharacterStatsSearch");
        StringAssert.Contains(admin, "FilteredAnalyticsCharacters");
        StringAssert.Contains(admin, "Items=\"FilteredAnalyticsCharacters\"");
        StringAssert.Contains(admin, "admin-character-stats-scroll");
        StringAssert.Contains(admin, "admin-character-stats-table");
        var characterTableStart = admin.IndexOf("<MudTable T=\"AdminAnalyticsTopCharacterRecord\"", StringComparison.Ordinal);
        var characterTableEnd = admin.IndexOf("</MudTable>", characterTableStart, StringComparison.Ordinal);
        Assert.IsFalse(admin[characterTableStart..characterTableEnd].Contains("RowsPerPage=\"10\"", StringComparison.Ordinal));
        StringAssert.Contains(admin, "Immediate=\"true\"");
        Assert.IsFalse(admin.Contains("@T(\"Top karakters\", \"Top characters\")", StringComparison.Ordinal));
        StringAssert.Contains(admin, "Analytics.StoryAnalytics");
        StringAssert.Contains(admin, "BuildAnalyticsStoryDetails");
        StringAssert.Contains(admin, "(Analytics.TopStories ?? []).Where");
        StringAssert.Contains(admin, "Stories.OrderBy(story => story.Title,");
        StringAssert.Contains(admin, "CreateEmptyAnalyticsStoryDetail");

        StringAssert.Contains(service, "AdminAnalyticsStoryDetailRecord");
        StringAssert.Contains(service, "StoryAnalytics");
        StringAssert.Contains(service, "average_listened_seconds_per_session");
        StringAssert.Contains(service, "last_listen_at");

        StringAssert.Contains(migration, "'story_analytics'");
        StringAssert.Contains(migration, "story_analytics as (");
        StringAssert.Contains(migration, "'unique_listeners'");
        StringAssert.Contains(migration, "interval '29 days'");
        StringAssert.Contains(migration, "character_play_stats as (");
        StringAssert.Contains(migration, "from public.story_characters as c");
        Assert.IsFalse(migration.Contains("limit 5", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void ResourceAndBlogAnalyticsExposePerItemBreakdowns()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20260506_admin_analytics_item_page_breakdowns.sql"));

        StringAssert.Contains(admin, "@T(\"Afslae per hulpbron\", \"Downloads per resource\")");
        StringAssert.Contains(admin, "Analytics.ResourceDownloadSummary.Items");
        StringAssert.Contains(admin, "@T(\"Besoeke per blog-blad\", \"Visits per blog page\")");
        StringAssert.Contains(admin, "Analytics.BlogVisitSummary.Pages");

        StringAssert.Contains(service, "AdminAnalyticsResourceDownloadItemRecord");
        StringAssert.Contains(service, "AdminAnalyticsBlogVisitPageRecord");
        StringAssert.Contains(service, "[property: JsonPropertyName(\"items\")]");
        StringAssert.Contains(service, "[property: JsonPropertyName(\"pages\")]");

        StringAssert.Contains(migration, "resource_download_items as (");
        StringAssert.Contains(migration, "'{resource_download_summary,items}'");
        StringAssert.Contains(migration, "blog_visit_pages as (");
        StringAssert.Contains(migration, "'{blog_visit_summary,pages}'");
    }

    [TestMethod]
    public void AnalyticsPanelsDoNotStretchSparseSections()
    {
        var css = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor.css"));

        StringAssert.Contains(css, ".admin-analytics-layout");
        StringAssert.Contains(css, "align-items: start;");
        StringAssert.Contains(css, ".admin-analytics-panel");
        StringAssert.Contains(css, "align-content: start;");
        StringAssert.Contains(css, ".admin-analytics-tabs");
        StringAssert.Contains(css, ".admin-usage-summary-grid");
        StringAssert.Contains(css, "align-items: stretch;");
        StringAssert.Contains(css, "margin-bottom: 1rem;");
        StringAssert.Contains(css, ".admin-subscriber-analytics-summary-layout");
        StringAssert.Contains(css, ".admin-subscriber-analytics-cards");
        StringAssert.Contains(css, ".admin-subscriber-analytics-controls");
        StringAssert.Contains(css, ".admin-subscriber-access-toggle");
        StringAssert.Contains(css, ".admin-subscriber-analytics-chart-shell");
        StringAssert.Contains(css, ".admin-subscriber-analytics-chart-shell ::deep .mud-chart");
        StringAssert.Contains(css, ".admin-subscriber-analytics-chart-shell ::deep svg text");
        StringAssert.Contains(css, "fill: #ffffff !important;");
        StringAssert.Contains(css, "min-height: 280px;");
        StringAssert.Contains(css, ".admin-subscriber-kpi-main");
        StringAssert.Contains(css, ".admin-subscriber-kpi-secondary");
        StringAssert.Contains(css, "grid-template-columns: minmax(0, 1fr) minmax(116px, 0.74fr);");
    }

    [TestMethod]
    public void AnalyticsTabShowsOortjiesClickAwardsCounter()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "IAdminManagementService.cs"));
        var engagementService = File.ReadAllText(GetRepoPath("Shink", "Services", "IEngagementTrackingService.cs"));
        var supabaseEngagementService = File.ReadAllText(GetRepoPath("Shink", "Services", "SupabaseEngagementTrackingService.cs"));
        var program = File.ReadAllText(GetRepoPath("Shink", "Program.cs"));
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20260708_oortjies_click_analytics.sql"));

        StringAssert.Contains(admin, "<MudTabPanel Text='@T(\"Toekennings\", \"Awards\")'>");
        StringAssert.Contains(admin, "admin-awards-analytics-section");
        StringAssert.Contains(admin, "@T(\"Oortjies geklik\", \"Oortjies clicked\")");
        StringAssert.Contains(admin, "AwardSummary.OortjiesClicked");
        StringAssert.Contains(admin, "AwardSummary.OortjiesClickedToday");
        StringAssert.Contains(admin, "AwardSummary.OortjiesClickedLast30Days");
        StringAssert.Contains(admin, "AwardSummary.UniqueSubscribers");
        StringAssert.Contains(admin, "AwardSummary.LastOortjiesClickedAt");
        StringAssert.Contains(admin, "private AdminAwardAnalyticsSummary AwardSummary =>");

        StringAssert.Contains(service, "AdminAwardAnalyticsSummary");
        StringAssert.Contains(service, "JsonPropertyName(\"award_summary\")");
        StringAssert.Contains(service, "JsonPropertyName(\"oortjies_clicked\")");

        StringAssert.Contains(engagementService, "RecordOortjiesClickAsync");
        StringAssert.Contains(supabaseEngagementService, "rest/v1/oortjies_click_events");
        StringAssert.Contains(program, "app.MapPost(\"/api/oortjies/click\"");
        StringAssert.Contains(program, "OortjiesClickTrackApiRequest");
        StringAssert.Contains(program, "NormalizeOortjiesClickSide");
        StringAssert.Contains(program, "RecordOortjiesClickAsync");

        StringAssert.Contains(migration, "create table if not exists public.oortjies_click_events");
        StringAssert.Contains(migration, "get_admin_analytics_snapshot_before_oortjies");
        StringAssert.Contains(migration, "{award_summary}");
        StringAssert.Contains(migration, "'oortjies_clicked'");
        StringAssert.Contains(migration, "grant select, insert, update, delete on table public.oortjies_click_events to service_role;");
        StringAssert.Contains(migration, "grant execute on function public.get_admin_analytics_snapshot() to service_role;");
    }

    [TestMethod]
    public void AnalyticsSnapshotFunctionsAreServiceRoleOnly()
    {
        var migration = File.ReadAllText(GetRepoPath("Shink", "Database", "migrations", "20260528_security_hardening.sql"));

        foreach (var functionName in new[] { "get_admin_analytics_snapshot()", "get_admin_analytics_snapshot_base()" })
        {
            StringAssert.Contains(migration, $"revoke all on function public.{functionName} from public, anon, authenticated;");
            StringAssert.Contains(migration, $"grant execute on function public.{functionName} to service_role;");
        }
    }

    [TestMethod]
    public void SubscriberAnalyticsCountsCurrentDistinctSubscribersOnly()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var subscriberId = Guid.NewGuid();
        var cancelledSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(subscriberId, "shink_app", "active", now, null, provider: "paystack", providerPaymentId: "paystack-new-today"),
            CreateSubscriptionRow(subscriberId, "shink_app", "active", EarlierToday(now, 1), null),
            CreateSubscriptionRow(cancelledSubscriberId, "discount_code", "cancelled", now, now, provider: "paystack", providerPaymentId: "paystack-cancelled-today"),
            CreateSubscriptionRow(Guid.NewGuid(), "wordpress_pmpro", "active", now, now),
            CreateSubscriptionRow(Guid.NewGuid(), "admin_override", "active", now, now),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "failed", now, null));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-new-today"),
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-cancelled-today"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(2, today.Signups);
        Assert.AreEqual(1, today.Cancellations);
    }

    [TestMethod]
    public void SubscriberTrendIncludesFreeSubscribers()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var validSubscriberId = Guid.NewGuid();
        var importedSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(validSubscriberId, "shink_app", "active", now, null, providerPaymentId: "paystack-valid-subscriber", provider: "paystack"),
            CreateSubscriptionRow(validSubscriberId, "shink_app", "active", EarlierToday(now, 2), null),
            CreateSubscriptionRow(importedSubscriberId, "shink_app", "active", now, null, tierCode: "gratis", providerPaymentId: "gratis-20260430"),
            CreateSubscriptionRow(Guid.NewGuid(), "admin_override", "active", now, null, tierCode: "gratis", providerPaymentId: "gratis-user-1"),
            CreateSubscriptionRow(Guid.NewGuid(), "wordpress_pmpro", "active", now, null, tierCode: "gratis", providerPaymentId: "gratis-user-2"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-valid-subscriber"));

        var metrics = InvokeBuildMembershipTrendMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodType == "day" && metric.PeriodKey == now.Date.ToString("yyyy-MM-dd"));

        Assert.AreEqual(2, today.Signups);
        Assert.AreEqual(0, today.Cancellations);

        var stats = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var todayStats = stats.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(2, todayStats.Signups);
        Assert.AreEqual(0, todayStats.Cancellations);
    }

    [TestMethod]
    public void SubscriberAnalyticsIncludesLedgerPaidRowsInNewSubscriberCounts()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackSubscriberId = Guid.NewGuid();
        var payfastSubscriberId = Guid.NewGuid();
        var payfastNullProviderSubscriberId = Guid.NewGuid();
        var legacySubscriberId = Guid.NewGuid();
        var cancelledPayfastSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(paystackSubscriberId, "shink_app", "active", now, null, provider: "paystack", providerPaymentId: "paystack-main-subscribe"),
            CreateSubscriptionRow(payfastSubscriberId, "shink_app", "active", now, null, provider: "payfast"),
            CreateSubscriptionRow(payfastNullProviderSubscriberId, "payfast", "active", now, null),
            CreateSubscriptionRow(legacySubscriberId, "shink_app", "active", now, null, provider: "paystack", providerPaymentId: "paystack-legacy-subscribe"),
            CreateSubscriptionRow(cancelledPayfastSubscriberId, "shink_app", "cancelled", now, now, provider: "payfast"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-main-subscribe"),
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-legacy-subscribe"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(5, today.Signups);
        Assert.AreEqual(0, today.Cancellations);

        var trend = InvokeBuildMembershipTrendMetrics(rows, revenueEvents);
        var todayTrend = trend.Single(metric => metric.PeriodType == "day" && metric.PeriodKey == now.Date.ToString("yyyy-MM-dd"));

        Assert.AreEqual(5, todayTrend.Signups);
        Assert.AreEqual(0, todayTrend.Cancellations);
    }

    [TestMethod]
    public void SubscriberCancellationCountsUsePaystackDisableWebhookEventsOnly()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackSubscriberId = Guid.NewGuid();
        var secondPaystackSubscriberId = Guid.NewGuid();
        var payfastSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                paystackSubscriberId,
                "shink_app",
                "active",
                now,
                now,
                provider: "paystack",
                providerPaymentId: "paystack-main-cancel"),
            CreateSubscriptionRow(
                secondPaystackSubscriberId,
                "shink_app",
                "active",
                now,
                now,
                provider: "paystack",
                providerTransactionId: "txn-second-cancel"),
            CreateSubscriptionRow(
                payfastSubscriberId,
                "shink_app",
                "cancelled",
                now,
                now,
                provider: "payfast"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-main-cancel"),
            CreateRevenueEvent(now, 0m, "subscription.create", providerTransactionId: "txn-second-cancel"),
            CreateRevenueEvent(now, 0m, "subscription.disable", providerPaymentId: "paystack-main-cancel"),
            CreateRevenueEvent(now, 0m, "subscription.disable", providerTransactionId: "txn-second-cancel"),
            CreateRevenueEvent(now, 0m, "subscription.disable", providerPaymentId: "paystack-main-cancel"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(3, today.Signups);
        Assert.AreEqual(2, today.Cancellations);

        var trend = InvokeBuildMembershipTrendMetrics(rows, revenueEvents);
        var todayTrend = trend.Single(metric => metric.PeriodType == "day" && metric.PeriodKey == now.Date.ToString("yyyy-MM-dd"));

        Assert.AreEqual(3, todayTrend.Signups);
        Assert.AreEqual(2, todayTrend.Cancellations);
    }

    [TestMethod]
    public void SubscriberAnalyticsCountsLedgerRowsWithoutPaystackSubscriptionCreateEvents()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackWithCreateId = Guid.NewGuid();
        var paystackWithoutCreateId = Guid.NewGuid();
        var payfastSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                paystackWithCreateId,
                "shink_app",
                "active",
                now,
                null,
                provider: "paystack",
                providerPaymentId: "sub_created"),
            CreateSubscriptionRow(
                paystackWithoutCreateId,
                "shink_app",
                "active",
                now,
                null,
                provider: "paystack",
                providerPaymentId: "sub_no_create"),
            CreateSubscriptionRow(
                payfastSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                provider: "payfast"));

        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "sub_created"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(3, today.Signups);
        Assert.AreEqual(0, today.Cancellations);

        var trend = InvokeBuildMembershipTrendMetrics(rows, revenueEvents);
        var todayTrend = trend.Single(metric => metric.PeriodType == "day" && metric.PeriodKey == now.Date.ToString("yyyy-MM-dd"));

        Assert.AreEqual(3, todayTrend.Signups);
        Assert.AreEqual(0, todayTrend.Cancellations);
    }

    [TestMethod]
    public void SubscriberAnalyticsCountsOnlyRowsWithActivePaystackSubscriptionCreateEvents()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                paystackSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                provider: "paystack",
                providerPaymentId: "sub_active_create"));

        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", "sub_active_create", eventStatus: "active"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(1, today.Signups);
    }

    [TestMethod]
    public void SubscriberMembershipDetailsIncludeLedgerPaidRows()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackSubscriberId = Guid.NewGuid();
        var payfastSubscriberId = Guid.NewGuid();
        var payfastNullProviderSubscriberId = Guid.NewGuid();
        var paystackNullProviderSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(paystackSubscriberId, "shink_app", "active", now, null, provider: "paystack", providerPaymentId: "paystack-list-1"),
            CreateSubscriptionRow(payfastSubscriberId, "shink_app", "active", now, null, provider: "payfast"),
            CreateSubscriptionRow(payfastNullProviderSubscriberId, "payfast", "active", now, null),
            CreateSubscriptionRow(paystackNullProviderSubscriberId, "shink_app", "active", now, null, providerPaymentId: "paystack-list-2"),
            CreateSubscriptionRow(Guid.NewGuid(), "wordpress_pmpro", "active", now, null));

        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(paystackSubscriberId, "paystack@shink.dev"),
            CreateSubscriberRow(payfastSubscriberId, "payfast@shink.dev"),
            CreateSubscriberRow(payfastNullProviderSubscriberId, "payfast-null@shink.dev"),
            CreateSubscriberRow(paystackNullProviderSubscriberId, "paystack-null@shink.dev"),
            CreateSubscriberRow(Guid.NewGuid(), "wordpress@shink.dev"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-list-1"),
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "paystack-list-2"));

        var details = InvokeBuildSubscriberMembershipDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails(),
            revenueEvents);

        Assert.AreEqual(4, details.Count);
        Assert.IsTrue(details.Any(detail => detail.Provider.Equals("payfast", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void SubscriberMembershipDetailsIncludePaystackRowsWithoutCreateWebhook()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paystackWithCreateId = Guid.NewGuid();
        var paystackWithoutCreateId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                paystackWithCreateId,
                "shink_app",
                "active",
                now,
                null,
                provider: "paystack",
                providerPaymentId: "sub_created"),
            CreateSubscriptionRow(
                paystackWithoutCreateId,
                "shink_app",
                "active",
                now,
                null,
                provider: "paystack",
                providerPaymentId: "sub_no_create"));
        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(paystackWithCreateId, "paystack@shink.dev"),
            CreateSubscriberRow(paystackWithoutCreateId, "missing-event@shink.dev"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "sub_created"));

        var details = InvokeBuildSubscriberMembershipDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails(),
            revenueEvents);

        Assert.AreEqual(2, details.Count);
        Assert.IsTrue(details.Any(detail => detail.Email == "paystack@shink.dev"));
        Assert.IsTrue(details.Any(detail => detail.Email == "missing-event@shink.dev"));
    }

    [TestMethod]
    public void SubscriberMembershipDetailsIncludeGratisUsersForAnalyticsFilter()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var paidSubscriberId = Guid.NewGuid();
        var gratisSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                paidSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "sub_paid"),
            CreateSubscriptionRow(
                gratisSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                tierCode: "gratis",
                provider: "paystack",
                providerPaymentId: $"gratis-{gratisSubscriberId:D}"),
            CreateSubscriptionRow(
                Guid.NewGuid(),
                "payfast",
                "active",
                now,
                null,
                tierCode: "all_stories_monthly",
                provider: "payfast"));
        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(paidSubscriberId, "paid@shink.dev"),
            CreateSubscriberRow(gratisSubscriberId, "free@shink.dev"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, "subscription.create", providerPaymentId: "sub_paid"));

        var details = InvokeBuildSubscriberMembershipDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails(),
            revenueEvents);

        Assert.AreEqual(3, details.Count);
        Assert.IsTrue(details.Any(detail => detail.Email == "paid@shink.dev"));
        Assert.IsTrue(details.Any(detail => detail.Email == "free@shink.dev" && detail.TierCode == "gratis"));

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var todayStats = metrics.Single(metric => metric.PeriodKey == "today");
        Assert.AreEqual(3, todayStats.Signups);

        var trend = InvokeBuildMembershipTrendMetrics(rows, revenueEvents);
        var todayTrend = trend.Single(metric => metric.PeriodType == "day" && metric.PeriodKey == now.Date.ToString("yyyy-MM-dd"));
        Assert.AreEqual(3, todayTrend.Signups);
    }

    [TestMethod]
    public void SubscriberMembershipDetailsUseSameSignupCandidatesAsSubscriberMetrics()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var returningFreeSubscriberId = Guid.NewGuid();
        var newFreeSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                returningFreeSubscriberId,
                "shink_app",
                "active",
                yesterday,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "old-paid-without-create-event"),
            CreateSubscriptionRow(
                returningFreeSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                tierCode: "gratis",
                provider: "paystack",
                providerPaymentId: $"gratis-{returningFreeSubscriberId:D}"),
            CreateSubscriptionRow(
                newFreeSubscriberId,
                "shink_app",
                "active",
                now,
                null,
                tierCode: "gratis",
                provider: "paystack",
                providerPaymentId: $"gratis-{newFreeSubscriberId:D}"));
        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(returningFreeSubscriberId, "returning-free@shink.dev"),
            CreateSubscriberRow(newFreeSubscriberId, "new-free@shink.dev"));
        var revenueEvents = CreateRevenueEvents();

        var metrics = InvokeBuildMembershipStatsMetrics(rows, revenueEvents);
        var todayStats = metrics.Single(metric => metric.PeriodKey == "today");
        var details = InvokeBuildSubscriberMembershipDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails(),
            revenueEvents);

        Assert.AreEqual(1, todayStats.Signups);
        Assert.AreEqual(1, details.Count(detail => detail.SubscribedAt.Date == now.Date));
        Assert.IsTrue(details.Any(detail => detail.Email == "returning-free@shink.dev" && detail.TierCode == "all_stories_monthly"));
    }

    [TestMethod]
    public void SubscriberSignupDetailsCountEachCustomerAtFirstSignupOnly()
    {
        var freeSignupDate = DateTimeOffset.Now.AddMonths(-2);
        var paidSignupDate = EarlierToday(DateTimeOffset.Now, 5);
        var convertedSubscriberId = Guid.NewGuid();
        var paidRenewalSubscriberId = Guid.NewGuid();
        var newPaidSubscriberId = Guid.NewGuid();
        var schoolSeatSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                convertedSubscriberId,
                "shink_app",
                "active",
                freeSignupDate,
                null,
                tierCode: "gratis",
                provider: "free",
                providerPaymentId: $"gratis-{convertedSubscriberId:D}"),
            CreateSubscriptionRow(
                convertedSubscriberId,
                "shink_app",
                "active",
                paidSignupDate,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "paid-conversion"),
            CreateSubscriptionRow(
                paidRenewalSubscriberId,
                "shink_app",
                "active",
                freeSignupDate,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "first-paid-subscription"),
            CreateSubscriptionRow(
                paidRenewalSubscriberId,
                "shink_app",
                "active",
                paidSignupDate,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "paid-renewal"),
            CreateSubscriptionRow(
                newPaidSubscriberId,
                "shink_app",
                "active",
                paidSignupDate,
                null,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerPaymentId: "new-paid-customer"),
            CreateSubscriptionRow(
                schoolSeatSubscriberId,
                "school_seat",
                "active",
                paidSignupDate,
                null,
                tierCode: "school_medium_yearly",
                provider: "free"));
        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(convertedSubscriberId, "converted@shink.dev"),
            CreateSubscriberRow(paidRenewalSubscriberId, "renewal@shink.dev"),
            CreateSubscriberRow(newPaidSubscriberId, "new-paid@shink.dev"),
            CreateSubscriberRow(schoolSeatSubscriberId, "school@shink.dev"));

        var details = InvokeBuildSubscriberSignupDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails());

        Assert.AreEqual(3, details.Count);
        Assert.IsTrue(details.Any(detail =>
            detail.Email == "converted@shink.dev" &&
            detail.TierCode == "all_stories_monthly" &&
            detail.SubscribedAt == paidSignupDate));
        Assert.IsFalse(details.Any(detail =>
            detail.Email == "converted@shink.dev" &&
            detail.TierCode == "gratis"));
        Assert.IsTrue(details.Any(detail =>
            detail.Email == "renewal@shink.dev" &&
            detail.TierCode == "all_stories_monthly" &&
            detail.SubscribedAt == freeSignupDate));
        Assert.IsTrue(details.Any(detail =>
            detail.Email == "new-paid@shink.dev" &&
            detail.TierCode == "all_stories_monthly" &&
            detail.SubscribedAt == paidSignupDate));
        Assert.IsFalse(details.Any(detail => detail.Email == "renewal@shink.dev" && detail.SubscribedAt == paidSignupDate));
        Assert.IsFalse(details.Any(detail => detail.Email == "school@shink.dev"));
    }

    [TestMethod]
    public void SubscriberSignupDetailsUseSupabasePaystackChargeEventsForPaidRows()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var today = EarlierToday(DateTimeOffset.Now, 5);
        var repeatSubscriberId = Guid.NewGuid();
        var wordpressSubscriberId = Guid.NewGuid();
        var newSubscriberId = Guid.NewGuid();
        var freeSubscriberId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(
                repeatSubscriberId,
                "shink_app",
                "cancelled",
                yesterday,
                null,
                79m,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerTransactionId: "repeat-old"),
            CreateSubscriptionRow(
                wordpressSubscriberId,
                "wordpress_pmpro",
                "active",
                yesterday,
                null,
                tierCode: "gratis",
                provider: "free",
                providerPaymentId: "wp-pmpro-current-123"),
            CreateSubscriptionRow(
                newSubscriberId,
                "shink_app",
                "active",
                yesterday,
                null,
                tierCode: "gratis",
                provider: "free",
                providerPaymentId: $"free-{newSubscriberId:D}"),
            CreateSubscriptionRow(
                newSubscriberId,
                "shink_app",
                "active",
                today,
                null,
                79m,
                tierCode: "all_stories_monthly",
                provider: "paystack",
                providerTransactionId: "new-today"),
            CreateSubscriptionRow(
                freeSubscriberId,
                "shink_app",
                "active",
                today,
                null,
                tierCode: "gratis",
                provider: "free",
                providerPaymentId: $"free-{freeSubscriberId:D}"));
        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(repeatSubscriberId, "repeat@shink.dev"),
            CreateSubscriberRow(wordpressSubscriberId, "wordpress@shink.dev"),
            CreateSubscriberRow(newSubscriberId, "new@shink.dev"),
            CreateSubscriberRow(freeSubscriberId, "free@shink.dev"));
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(yesterday, 7900m, providerTransactionId: "repeat-old", customerId: "101", customerEmail: "repeat@shink.dev"),
            CreateRevenueEvent(today, 7900m, providerTransactionId: "repeat-today", customerId: "101", customerEmail: "repeat@shink.dev"),
            CreateRevenueEvent(today, 5500m, providerTransactionId: "wordpress-today", customerId: "102", customerEmail: "wordpress@shink.dev"),
            CreateRevenueEvent(today, 7900m, providerTransactionId: "new-today", customerId: "201", customerEmail: "new@shink.dev"));

        var details = InvokeBuildSubscriberSignupDetails(
            subscribers,
            rows,
            CreateEmptyTierDetails(),
            revenueEvents);

        Assert.IsTrue(details.Any(detail => detail.Email == "new@shink.dev" && detail.Provider == "paystack"));
        Assert.IsFalse(details.Any(detail => detail.Email == "new@shink.dev" && detail.TierCode == "gratis"));
        Assert.IsFalse(details.Any(detail => detail.Email == "repeat@shink.dev" && detail.SubscribedAt.Date == today.Date));
        Assert.IsFalse(details.Any(detail => detail.Email == "wordpress@shink.dev" && detail.SubscribedAt.Date == today.Date));
        Assert.IsTrue(details.Any(detail => detail.Email == "free@shink.dev" && detail.TierCode == "gratis"));
    }

    [TestMethod]
    public void SuspendedPaystackSubscriberIsRecoveredAtFirstSuccessfulChargeOnly()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now.AddHours(-1);
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active",
            paidAt.AddMonths(-3), null, 79m, "all_stories_monthly", "SUB_returning", "paystack", subscriptionId: subscriptionId));
        var subscribers = CreateSubscriberRows(CreateSubscriberRow(subscriberId, "returning@shink.dev"));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-4), "suspended", firstFailedAt: paidAt.AddDays(-10)));
        var events = CreateRevenueEvents(
            CreateRevenueEvent(paidAt, 7900m, providerPaymentId: "SUB_returning", customerId: "returning", customerEmail: "returning@shink.dev"),
            CreateRevenueEvent(paidAt, 7900m, providerPaymentId: "SUB_returning", customerId: "returning", customerEmail: "returning@shink.dev"),
            CreateRevenueEvent(paidAt.AddDays(1), 7900m, providerPaymentId: "SUB_returning", customerId: "returning", customerEmail: "returning@shink.dev"));

        var details = InvokeBuildRecoveredSubscriberDetails(subscribers, rows, events, recoveries);

        Assert.AreEqual(1, details.Count, "Duplicate webhooks and later regular renewals must not add recoveries.");
        Assert.AreEqual(subscriberId, details[0].SubscriberId);
        Assert.AreEqual(paidAt, details[0].RecoveredAt);
        Assert.AreEqual("paystack", details[0].Provider);
        Assert.AreEqual(0, InvokeBuildSubscriberSignupDetails(subscribers, rows, CreateEmptyTierDetails(), events).Count);
    }

    [TestMethod]
    public void FailedPaidHistoryPreventsReturningSubscriberBeingCountedAsNewPaidOrFree()
    {
        var subscriberId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now.AddHours(-1);
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(subscriberId, "shink_app", "failed", paidAt.AddMonths(-3), null,
                79m, "all_stories_monthly", "SUB_old", "paystack"),
            CreateSubscriptionRow(subscriberId, "shink_app", "active", paidAt.AddMinutes(-1), null,
                tierCode: "gratis", provider: "free", providerPaymentId: "free-returning"),
            CreateSubscriptionRow(subscriberId, "shink_app", "active", paidAt, null,
                79m, "all_stories_monthly", "SUB_returning", "paystack"));
        var subscribers = CreateSubscriberRows(CreateSubscriberRow(subscriberId, "returning@shink.dev"));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m,
            providerPaymentId: "SUB_returning", customerEmail: "returning@shink.dev"));

        Assert.AreEqual(0, InvokeBuildSubscriberSignupDetails(subscribers, rows, CreateEmptyTierDetails(), events).Count);
        Assert.AreEqual(0, InvokeBuildSubscriberSignupDetails(subscribers, rows, CreateEmptyTierDetails()).Count,
            "The ledger fallback must also retain failed paid history.");
    }

    [TestMethod]
    [DataRow("AUTH_recurring")]
    [DataRow("sha256:956cf167672b4976ecd126c9dbb0408500ecbe34c679aa33bcb5eb2b734201da")]
    public void PaystackRecoveryCanMatchAuthorizationWithoutSubscriptionCode(string storedAuthorization)
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active",
            paidAt.AddMonths(-2), null, 79m, "all_stories_monthly", "SUB_recurring", "paystack",
            subscriptionId: subscriptionId, providerToken: "AUTH_recurring"));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m, authorizationCode: storedAuthorization));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));

        Assert.AreEqual(1, InvokeBuildRecoveredSubscriberDetails(
            CreateSubscriberRows(CreateSubscriberRow(subscriberId, "returning@shink.dev")), rows, events, recoveries).Count);
    }

    [TestMethod]
    public void PaymentForDifferentAgreementDoesNotRecoverSuspendedSubscription()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "failed",
            paidAt.AddMonths(-2), null, 79m, "all_stories_monthly", "SUB_old", "paystack",
            subscriptionId: subscriptionId, providerToken: "AUTH_shared"));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m,
            authorizationCode: "AUTH_shared", subscriptionCode: "SUB_new"));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));

        Assert.AreEqual(0, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows, events, recoveries).Count);
    }

    [TestMethod]
    public void ManuallyCancelledPaystackAgreementDoesNotCountAsRecovered()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now;
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));
        var charge = CreateRevenueEvent(paidAt, 7900m, providerPaymentId: "SUB_cancelled");
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active",
            paidAt.AddMonths(-2), paidAt.AddDays(-1), 79m, "all_stories_monthly", "SUB_cancelled", "paystack",
            subscriptionId: subscriptionId));

        Assert.AreEqual(0, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows,
            CreateRevenueEvents(charge), recoveries).Count);

        SetProperty(((IList)rows)[0]!, "CancelledAt", null);
        var cancellation = CreateRevenueEvent(paidAt.AddDays(-1), 0m,
            eventType: "subscription.disable", providerPaymentId: "SUB_cancelled");
        Assert.AreEqual(0, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows,
            CreateRevenueEvents(charge, cancellation), recoveries).Count,
            "Cancellation webhooks must remain authoritative even if a later renewal cleared cancelled_at.");
    }

    [TestMethod]
    public void LaterCancellationPreservesHistoricalRecovery()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now.AddDays(-2);
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "cancelled",
            paidAt.AddMonths(-2), paidAt.AddDays(1), 79m, "all_stories_monthly", "SUB_returned", "paystack",
            subscriptionId: subscriptionId));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m, providerPaymentId: "SUB_returned"));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));

        Assert.AreEqual(paidAt, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows, events, recoveries).Single().RecoveredAt);
    }

    [TestMethod]
    public void SuspendedSubscriberWithoutSuccessfulPositivePaymentIsNotRecovered()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var now = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "failed",
            now.AddMonths(-2), null, 79m, "all_stories_monthly", "SUB_unpaid", "paystack", subscriptionId: subscriptionId));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            now.AddDays(-2), "suspended", firstFailedAt: now.AddDays(-5)));
        var events = CreateRevenueEvents(
            CreateRevenueEvent(now, 0m, providerPaymentId: "SUB_unpaid"),
            CreateRevenueEvent(now, 7900m, providerPaymentId: "SUB_unpaid", eventStatus: "failed"),
            CreateRevenueEvent(now.AddDays(-6), 7900m, providerPaymentId: "SUB_unpaid"));

        Assert.AreEqual(0, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows, events, recoveries).Count);
    }

    [TestMethod]
    public void RecordedRecoveryUsesResolutionWhenChargeHistoryIsUnavailable()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active",
            paidAt.AddMonths(-2), null, 79m, "all_stories_monthly", "SUB_recovered", "paystack", subscriptionId: subscriptionId));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack", paidAt, "recovered"));

        Assert.AreEqual(paidAt, InvokeBuildRecoveredSubscriberDetails(CreateSubscriberRows(), rows, CreateRevenueEvents(), recoveries).Single().RecoveredAt);
    }

    [TestMethod]
    public void ReportSnapshotMovesReactivationWithUpdatedSignupDateOutOfNewSubscribers()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now.AddMinutes(-1);
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active", paidAt,
            null, 79m, "all_stories_monthly", "SUB_returned", "paystack", subscriptionId: subscriptionId));
        var subscribers = CreateSubscriberRows(CreateSubscriberRow(subscriberId, "returned@shink.dev"));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m,
            providerPaymentId: "SUB_returned", customerEmail: "returned@shink.dev"));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildSubscriberReportsSnapshot", BindingFlags.Static | BindingFlags.NonPublic)!;
        var args = method.GetParameters().Select(parameter => parameter.Name switch
        {
            "panel" => (object)AdminReportPanel.All,
            "subscribers" => subscribers,
            "subscriptions" => rows,
            "revenueEvents" => events,
            "recoveries" => recoveries,
            "wordPressSubscriberReports" => null,
            "paystackSubscriptionCreateIdentifiers" => new HashSet<string>(),
            _ => Activator.CreateInstance(typeof(List<>).MakeGenericType(parameter.ParameterType.GetGenericArguments()[0]))
        }).ToArray();

        var snapshot = (AdminSubscriberReportsSnapshot)method.Invoke(null, args)!;

        Assert.IsEmpty(snapshot.SignupDetails);
        Assert.AreEqual(subscriberId, snapshot.RecoveredSubscriberDetails.Single().SubscriberId);
        Assert.AreEqual(paidAt, snapshot.RecoveredSubscriberDetails.Single().RecoveredAt);
    }

    [TestMethod]
    public void ImportedPaystackSubscriberCanBeRecoveredWithoutBecomingNew()
    {
        var subscriberId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var paidAt = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "wordpress_pmpro", "failed",
            paidAt.AddYears(-1), null, 79m, "all_stories_monthly", "SUB_imported", "paystack", subscriptionId: subscriptionId));
        var subscribers = CreateSubscriberRows(CreateSubscriberRow(subscriberId, "imported@shink.dev"));
        var events = CreateRevenueEvents(CreateRevenueEvent(paidAt, 7900m,
            providerPaymentId: "SUB_imported", customerEmail: "imported@shink.dev"));
        var recoveries = CreateSubscriptionRecoveryRows(CreateSubscriptionRecoveryRow(subscriptionId, "paystack",
            paidAt.AddDays(-2), "suspended", firstFailedAt: paidAt.AddDays(-5)));

        Assert.AreEqual(1, InvokeBuildRecoveredSubscriberDetails(subscribers, rows, events, recoveries).Count);
        Assert.IsEmpty(InvokeBuildSubscriberSignupDetails(subscribers, rows, CreateEmptyTierDetails(), events));
    }

    [TestMethod]
    public void FirstPaystackPurchaseRemainsNewSubscriber()
    {
        var subscriberId = Guid.NewGuid();
        var now = DateTimeOffset.Now;
        var rows = CreateSubscriptionRows(CreateSubscriptionRow(subscriberId, "shink_app", "active", now,
            null, 79m, "all_stories_monthly", "SUB_first", "paystack"));
        var subscribers = CreateSubscriberRows(CreateSubscriberRow(subscriberId, "new@shink.dev"));
        var events = CreateRevenueEvents(CreateRevenueEvent(now, 7900m, providerPaymentId: "SUB_first", customerEmail: "new@shink.dev"));

        Assert.AreEqual(1, InvokeBuildSubscriberSignupDetails(subscribers, rows, CreateEmptyTierDetails(), events).Count);
        Assert.AreEqual(0, InvokeBuildRecoveredSubscriberDetails(subscribers, rows, events, CreateSubscriptionRecoveryRows()).Count);
    }

    [TestMethod]
    public void SubscriberAnalyticsAccessToggleScopesSummaryCardsAndDetailGrid()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));

        StringAssert.Contains(admin, "var todaySubscriberMetric = GetAccessFilteredSubscriberMetric(\"today\");");
        StringAssert.Contains(admin, "var monthlySubscriberMetric = GetAccessFilteredSubscriberMetric(\"this_month\");");
        StringAssert.Contains(admin, "var yearlySubscriberMetric = GetAccessFilteredSubscriberMetric(\"this_year\");");
        StringAssert.Contains(admin, "AccessFilteredActiveSubscriberAnalyticsTotal");
        StringAssert.Contains(admin, "AccessFilteredSubscriberMembershipDetails");
        StringAssert.Contains(admin, "SubscriberReports.SignupDetails");
        StringAssert.Contains(admin, "@T(\"Detail tipe\", \"Detail type\")");
        StringAssert.Contains(admin, "CountSubscriberMembershipDetailsInPeriod");
        StringAssert.Contains(admin, "SubscriberAccessFilterPaid => IsPaidSubscriberMembershipDetail(detail)");
    }

    [TestMethod]
    public void SubscriberTimeSeriesSelectionScopesCardsAndDetailGrid()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));

        StringAssert.Contains(admin, "private string selectedSubscriberTrendPeriod = SubscriberTrendPeriodDay;");
        StringAssert.Contains(admin, "SelectedSubscriberDrilldownPeriod = GetSubscriberDrilldownPeriodForTrendPeriod(normalizedPeriod);");
        StringAssert.Contains(admin, "private static string GetSubscriberDrilldownPeriodForTrendPeriod(string trendPeriod)");
        StringAssert.Contains(admin, "SubscriberTrendPeriodMonth => \"this_month\"");
        StringAssert.Contains(admin, "SubscriberTrendPeriodYear => \"this_year\"");
        StringAssert.Contains(admin, "selectedSubscriberTrendPeriod = GetSubscriberTrendPeriodForDrilldownPeriod(periodKey);");
        StringAssert.Contains(admin, "BuildAccessFilteredSubscriberTrendMetrics(");
        StringAssert.Contains(admin, "IsSelectedSubscriberAccessFilter(SubscriberAccessFilterAll)");
    }

    [TestMethod]
    public void SubscriberAnalyticsChartCanSwitchBetweenLineAndBar()
    {
        var admin = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));

        StringAssert.Contains(admin, "private const string SubscriberChartTypeLine = \"line\";");
        StringAssert.Contains(admin, "private const string SubscriberChartTypeBar = \"bar\";");
        StringAssert.Contains(admin, "SelectedSubscriberChartType");
        StringAssert.Contains(admin, "SubscriberTrendChartType");
        StringAssert.Contains(admin, "ChartType=\"@SubscriberTrendChartType\"");
        StringAssert.Contains(admin, "@T(\"Grafiek\", \"Chart\")");
        StringAssert.Contains(admin, "@T(\"Lyn\", \"Line\")");
        StringAssert.Contains(admin, "@T(\"Staaf\", \"Bar\")");
        StringAssert.Contains(admin, "admin-subscriber-analytics-toolbar");
        StringAssert.Contains(admin, "admin-subscriber-chart-toolbar");
        StringAssert.Contains(admin, "admin-subscriber-chart-type-toggle");
        StringAssert.Contains(admin, "GetSubscriberChartTypeButtonClass(SubscriberChartTypeLine)");
        StringAssert.Contains(admin, "GetSubscriberChartTypeButtonClass(SubscriberChartTypeBar)");
    }

    [TestMethod]
    public void RevenueAnalyticsUsesRecordedLedgerAmountsOnly()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 123.45m),
            CreateSubscriptionRow(Guid.NewGuid(), "discount_code", "active", now, null, 25m),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 0m),
            CreateSubscriptionRow(Guid.NewGuid(), "wordpress_pmpro", "active", now, null, 700m),
            CreateSubscriptionRow(Guid.NewGuid(), "admin_override", "active", now, null, 500m),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "failed", now, null, 600m));
        var wordpressSnapshot = CreateWordPressRevenueSnapshot("today", 99, 9999m);
        var revenueEvents = CreateRevenueEvents();

        var metrics = InvokeBuildSalesRevenueMetrics(wordpressSnapshot, rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");

        Assert.AreEqual(2, today.SalesCount);
        Assert.AreEqual(148.45m, today.RevenueZar);
    }

    [TestMethod]
    public void RevenueAnalyticsUsesPaystackChargeEventsWhenRecentRowsHaveNoRecordedAmounts()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var olderThanEventCoverage = now.AddDays(-10);
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, null, tierCode: "all_stories_monthly", providerPaymentId: "SUB_live_1", provider: "paystack"),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, null, tierCode: "all_stories_monthly", providerPaymentId: "checkout-live-1", provider: "paystack"),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", EarlierToday(now, 30), null, 149m, tierCode: "all_stories_monthly", providerPaymentId: "payfast-live-1", provider: "payfast"),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", olderThanEventCoverage, null, 79m, tierCode: "all_stories_monthly", providerPaymentId: "historic-paystack-1", provider: "paystack"));
        var wordpressSnapshot = CreateWordPressRevenueSnapshot("today", 99, 9999m);
        var revenueEvents = CreateRevenueEvents(
            CreateRevenueEvent(now, 7900),
            CreateRevenueEvent(EarlierToday(now, 20), 5500));

        var metrics = InvokeBuildSalesRevenueMetrics(wordpressSnapshot, rows, revenueEvents);
        var today = metrics.Single(metric => metric.PeriodKey == "today");
        var allTime = metrics.Single(metric => metric.PeriodKey == "all_time");

        Assert.AreEqual(3, today.SalesCount);
        Assert.AreEqual(283m, today.RevenueZar);
        Assert.AreEqual(4, allTime.SalesCount);
        Assert.AreEqual(362m, allTime.RevenueZar);
    }

    [TestMethod]
    public void RevenueAnalyticsIncludesMobileSubscriptionsUsingTheirRecordedAmountsAndDates()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var appleSubscriber = Guid.NewGuid();
        var androidSubscriber = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(appleSubscriber, "shink_app", "active", now, null, 99m,
                tierCode: "all_stories_monthly", provider: "apple", providerPaymentId: "apple-original", providerTransactionId: "apple-transaction"),
            CreateSubscriptionRow(androidSubscriber, "shink_app", "active", now, null, 87.50m,
                tierCode: "all_stories_monthly", provider: "google_play", providerPaymentId: "google-token", providerTransactionId: "google-order"),
            CreateSubscriptionRow(appleSubscriber, "shink_app", "cancelled", now.AddDays(-40), now.AddDays(-10), 99m,
                tierCode: "all_stories_monthly", provider: "apple", providerPaymentId: "old-apple"),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "failed", now, null, 99m, provider: "apple"));
        var events = CreateRevenueEvents(CreateRevenueEvent(now, 7900));
        var metrics = InvokeBuildSalesRevenueMetrics(CreateWordPressRevenueSnapshot("today", 0, 0m), rows, events);
        var today = metrics.Single(metric => metric.PeriodKey == "today");
        Assert.AreEqual(3, today.SalesCount);
        Assert.AreEqual(265.50m, today.RevenueZar);
        Assert.AreEqual(364.50m, metrics.Single(metric => metric.PeriodKey == "all_time").RevenueZar);

        var subscribers = CreateSubscriberRows(
            CreateSubscriberRow(appleSubscriber, "ios@example.com"),
            CreateSubscriberRow(androidSubscriber, "android@example.com"));
        var method = typeof(SupabaseAdminManagementService).GetMethod("BuildSalesRevenueDetails", BindingFlags.NonPublic | BindingFlags.Static)!;
        var details = (IReadOnlyList<AdminSalesRevenueDetailRecord>)method.Invoke(null, [subscribers, rows, CreateEmptyTierDetails(), events])!;
        var apple = details.Single(detail => detail.Reference == "apple-transaction");
        Assert.AreEqual("apple", apple.Provider);
        Assert.AreEqual("ios@example.com", apple.Email);
        Assert.AreEqual(99m, apple.RevenueZar);
        Assert.AreEqual(now, apple.SoldAt);
        var android = details.Single(detail => detail.Provider == "google_play");
        Assert.AreEqual("android@example.com", android.Email);
        Assert.AreEqual("google-order", android.Reference);
        Assert.AreEqual(87.50m, android.RevenueZar);
        Assert.AreEqual(4, details.Count);
    }

    [TestMethod]
    public void RevenueAnalyticsCurrentPeriodsUseCalendarBoundaries()
    {
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2));
        var todayStart = new DateTimeOffset(now.Date, now.Offset);
        var currentWeekStart = new DateTimeOffset(GetStartOfWeek(now.Date), now.Offset);
        var currentMonthStart = new DateTimeOffset(new DateTime(now.Year, now.Month, 1), now.Offset);
        var currentYearStart = new DateTimeOffset(new DateTime(now.Year, 1, 1), now.Offset);
        var saleDates = new[]
        {
            todayStart,
            todayStart.AddTicks(-1),
            currentWeekStart,
            currentWeekStart.AddTicks(-1),
            currentMonthStart,
            currentMonthStart.AddTicks(-1),
            currentYearStart,
            currentYearStart.AddTicks(-1),
            now
        }
        .Distinct()
        .ToArray();
        var rows = CreateSubscriptionRows(
            saleDates
                .Select(date => CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", date, null, 10m))
                .ToArray());

        var metrics = InvokeBuildSalesRevenueMetrics(
            CreateWordPressRevenueSnapshot("today", 0, 0m),
            rows,
            CreateRevenueEvents());

        AssertPeriodMetric(metrics, "current_day", saleDates, date => date >= todayStart && date <= now);
        AssertPeriodMetric(metrics, "current_week", saleDates, date => date >= currentWeekStart && date <= now);
        AssertPeriodMetric(metrics, "current_month", saleDates, date => date >= currentMonthStart && date <= now);
        AssertPeriodMetric(metrics, "current_year", saleDates, date => date >= currentYearStart && date <= now);
    }

    [TestMethod]
    public void RevenueAnalyticsCalculatesMonthlyAndYearlyMrrFromActiveProviderBilling()
    {
        var now = EarlierToday(DateTimeOffset.Now, 5);
        var yearlyAttentionSubscriptionId = Guid.NewGuid();
        var monthlyAttentionSubscriptionId = Guid.NewGuid();
        var rows = CreateSubscriptionRows(
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 79m, tierCode: "all_stories_monthly", provider: "paystack", billingPeriodMonths: 1),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 790m, tierCode: "all_stories_yearly", provider: "payfast", billingPeriodMonths: 12),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 790m, tierCode: "all_stories_yearly", provider: "paystack", billingPeriodMonths: 12, subscriptionId: yearlyAttentionSubscriptionId),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 79m, tierCode: "all_stories_monthly", provider: "payfast", billingPeriodMonths: 1, subscriptionId: monthlyAttentionSubscriptionId),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "cancelled", now, now, 79m, tierCode: "all_stories_monthly", provider: "paystack", billingPeriodMonths: 1),
            CreateSubscriptionRow(Guid.NewGuid(), "admin_override", "active", now, null, 500m, tierCode: "all_stories_monthly", provider: "manual", billingPeriodMonths: 1),
            CreateSubscriptionRow(Guid.NewGuid(), "wordpress_pmpro", "active", now, null, 79m, tierCode: "all_stories_monthly", provider: "paystack", billingPeriodMonths: 1),
            CreateSubscriptionRow(Guid.NewGuid(), "shink_app", "active", now, null, 6250m, tierCode: "school_small_yearly", provider: "paystack", billingPeriodMonths: 12));
        var recoveries = CreateSubscriptionRecoveryRows(
            CreateSubscriptionRecoveryRow(yearlyAttentionSubscriptionId, provider: "paystack", resolvedAt: null),
            CreateSubscriptionRecoveryRow(monthlyAttentionSubscriptionId, provider: "payfast", resolvedAt: null));

        var metrics = InvokeBuildRecurringRevenueMetrics(rows, recoveries);
        var total = metrics.Single(metric => metric.SegmentKey == "total");
        var monthly = metrics.Single(metric => metric.SegmentKey == "monthly");
        var yearly = metrics.Single(metric => metric.SegmentKey == "yearly");

        Assert.AreEqual(4, total.ActiveSubscriptions);
        Assert.AreEqual(2, total.ActualActiveSubscriptions);
        Assert.AreEqual(1738m, total.BillingAmountZar);
        Assert.AreEqual(289.67m, total.MonthlyRecurringRevenueZar);
        Assert.AreEqual(144.83m, total.ActualMonthlyRecurringRevenueZar);
        Assert.AreEqual(2, total.AttentionSubscriptions);
        Assert.AreEqual(158m, monthly.MonthlyRecurringRevenueZar);
        Assert.AreEqual(79m, monthly.ActualMonthlyRecurringRevenueZar);
        Assert.AreEqual(1, monthly.AttentionSubscriptions);
        Assert.AreEqual(131.67m, yearly.MonthlyRecurringRevenueZar);
        Assert.AreEqual(65.83m, yearly.ActualMonthlyRecurringRevenueZar);
        Assert.AreEqual(1, yearly.AttentionSubscriptions);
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

    private static void AssertPeriodMetric(
        IReadOnlyList<AdminSalesRevenueMetric> metrics,
        string periodKey,
        IReadOnlyList<DateTimeOffset> saleDates,
        Func<DateTimeOffset, bool> isExpected)
    {
        var metric = metrics.Single(metric => metric.PeriodKey == periodKey);
        var expectedCount = saleDates.Count(isExpected);
        Assert.AreEqual(expectedCount, metric.SalesCount);
        Assert.AreEqual(expectedCount * 10m, metric.RevenueZar);
    }

    // Relative "today" fixtures must stay in today when the suite runs just after midnight.
    private static DateTimeOffset EarlierToday(DateTimeOffset reference, int minutes)
    {
        var elapsedTicks = reference.TimeOfDay.Ticks;
        var offsetTicks = Math.Min(TimeSpan.FromMinutes(minutes).Ticks, elapsedTicks / 2);
        return reference.AddTicks(-offsetTicks);
    }

    private static DateTime GetStartOfWeek(DateTime value)
    {
        var dayOfWeek = value.DayOfWeek;
        var daysSinceMonday = ((int)dayOfWeek + 6) % 7;
        return value.AddDays(-daysSinceMonday);
    }

    private static IReadOnlyList<AdminMembershipStatsMetric> InvokeBuildMembershipStatsMetrics(
        object rows,
        object? revenueEvents = null)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildMembershipStatsMetrics",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var events = revenueEvents ?? CreateRevenueEvents();
        var paystackCreateIdentifiers = BuildPaystackSubscriptionCreateIdentifiers(events);
        var result = method.Invoke(null, [rows, paystackCreateIdentifiers, events]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminMembershipStatsMetric>)result).ToArray();
    }

    private static IReadOnlyList<AdminSubscriberTrendMetric> InvokeBuildMembershipTrendMetrics(
        object rows,
        object? revenueEvents = null)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildMembershipTrendMetrics",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var events = revenueEvents ?? CreateRevenueEvents();
        var paystackCreateIdentifiers = BuildPaystackSubscriptionCreateIdentifiers(events);
        var result = method.Invoke(null, [rows, paystackCreateIdentifiers, events]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminSubscriberTrendMetric>)result).ToArray();
    }

    private static IReadOnlyList<AdminSalesRevenueMetric> InvokeBuildSalesRevenueMetrics(object wordpressSnapshot, object rows, object revenueEvents)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildSalesRevenueMetrics",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var tierDetails = CreateEmptyTierDetails();
        var result = method.Invoke(null, [wordpressSnapshot, rows, tierDetails, revenueEvents]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminSalesRevenueMetric>)result).ToArray();
    }

    private static IReadOnlyList<AdminRecurringRevenueMetric> InvokeBuildRecurringRevenueMetrics(object rows, object? recoveries = null)
    {
        var method = typeof(SupabaseAdminManagementService)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(method =>
                method.Name == "BuildRecurringRevenueMetrics" &&
                method.GetParameters().Length == (recoveries is null ? 1 : 2));

        Assert.IsNotNull(method);
        var result = recoveries is null
            ? method.Invoke(null, [rows])
            : method.Invoke(null, [rows, recoveries]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminRecurringRevenueMetric>)result).ToArray();
    }

    private static IReadOnlyList<AdminSubscriberMembershipDetailRecord> InvokeBuildSubscriberMembershipDetails(
        object subscribers,
        object rows,
        object tierDetails,
        object? revenueEvents = null)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildSubscriberMembershipDetails",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var events = revenueEvents ?? CreateRevenueEvents();
        var paystackCreateIdentifiers = BuildPaystackSubscriptionCreateIdentifiers(events);
        var result = method.Invoke(null, [subscribers, rows, tierDetails, paystackCreateIdentifiers]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminSubscriberMembershipDetailRecord>)result).ToArray();
    }

    private static IReadOnlyList<AdminSubscriberMembershipDetailRecord> InvokeBuildSubscriberSignupDetails(
        object subscribers,
        object rows,
        object tierDetails,
        object? revenueEvents = null)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildSubscriberSignupDetails",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var events = revenueEvents ?? CreateRevenueEvents();
        var result = method.Invoke(null, [subscribers, rows, tierDetails, events]);
        Assert.IsNotNull(result);
        return ((IEnumerable<AdminSubscriberMembershipDetailRecord>)result).ToArray();
    }

    private static IReadOnlyList<AdminRecoveredSubscriberDetailRecord> InvokeBuildRecoveredSubscriberDetails(
        object subscribers, object rows, object revenueEvents, object recoveries)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildRecoveredSubscriberDetails", BindingFlags.NonPublic | BindingFlags.Static)!;
        return ((IEnumerable<AdminRecoveredSubscriberDetailRecord>)method.Invoke(null,
            [subscribers, rows, CreateEmptyTierDetails(), revenueEvents, recoveries])!).ToArray();
    }

    private static object BuildPaystackSubscriptionCreateIdentifiers(object revenueEvents)
    {
        var method = typeof(SupabaseAdminManagementService).GetMethod(
            "BuildPaystackSubscriptionCreateIdentifiers",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.IsNotNull(method);
        var result = method.Invoke(null, [revenueEvents]);
        Assert.IsNotNull(result);
        return result;
    }

    private static object CreateSubscriptionRows(params object[] rows)
    {
        var rowType = GetSubscriptionRowType();
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
        foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static object CreateSubscriberRows(params object[] rows)
    {
        var rowType = GetSubscriberRowType();
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
        foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static object CreateSubscriptionRecoveryRows(params object[] rows)
    {
        var rowType = GetSubscriptionRecoveryRowType();
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
        foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static object CreateSubscriptionRow(
        Guid subscriberId,
        string sourceSystem,
        string status,
        DateTimeOffset? subscribedAt,
        DateTimeOffset? cancelledAt,
        decimal? billingAmountZar = null,
        string? tierCode = null,
        string? providerPaymentId = null,
        string? provider = null,
        string? providerTransactionId = null,
        int? billingPeriodMonths = null,
        Guid? subscriptionId = null,
        string? providerToken = null)
    {
        var rowType = GetSubscriptionRowType();
        var row = Activator.CreateInstance(rowType)!;
        SetProperty(row, "SubscriptionId", subscriptionId ?? Guid.NewGuid());
        SetProperty(row, "SubscriberId", subscriberId);
        SetProperty(row, "SourceSystem", sourceSystem);
        SetProperty(row, "Provider", provider);
        SetProperty(row, "Status", status);
        SetProperty(row, "SubscribedAt", subscribedAt);
        SetProperty(row, "CancelledAt", cancelledAt);
        SetProperty(row, "BillingAmountZar", billingAmountZar);
        SetProperty(row, "BillingPeriodMonths", billingPeriodMonths);
        SetProperty(row, "TierCode", tierCode);
        SetProperty(row, "ProviderPaymentId", providerPaymentId);
        SetProperty(row, "ProviderTransactionId", providerTransactionId);
        SetProperty(row, "ProviderToken", providerToken);
        return row;
    }

    private static object CreateSubscriptionRecoveryRow(
        Guid subscriptionId,
        string? provider = null,
        DateTimeOffset? resolvedAt = null,
        string? resolution = null,
        DateTimeOffset? firstFailedAt = null)
    {
        var rowType = GetSubscriptionRecoveryRowType();
        var row = Activator.CreateInstance(rowType)!;
        SetProperty(row, "RecoveryId", Guid.NewGuid());
        SetProperty(row, "SubscriptionId", subscriptionId);
        SetProperty(row, "Provider", provider);
        SetProperty(row, "ProviderPaymentId", null);
        SetProperty(row, "FirstFailedAt", firstFailedAt ?? DateTimeOffset.Now.AddDays(-1));
        SetProperty(row, "GraceEndsAt", DateTimeOffset.Now.AddDays(3));
        SetProperty(row, "CreatedAt", DateTimeOffset.Now.AddDays(-1));
        SetProperty(row, "ResolvedAt", resolvedAt);
        SetProperty(row, "Resolution", resolution);
        return row;
    }

    private static object CreateSubscriberRow(Guid subscriberId, string email)
    {
        var rowType = GetSubscriberRowType();
        var row = Activator.CreateInstance(rowType)!;
        SetProperty(row, "SubscriberId", subscriberId);
        SetProperty(row, "Email", email);
        SetProperty(row, "FirstName", null);
        SetProperty(row, "LastName", null);
        SetProperty(row, "DisplayName", null);
        SetProperty(row, "MobileNumber", null);
        SetProperty(row, "ProfileImageUrl", null);
        SetProperty(row, "CreatedAt", DateTimeOffset.Now);
        SetProperty(row, "UpdatedAt", DateTimeOffset.Now);
        SetProperty(row, "DisabledAt", null);
        SetProperty(row, "DisabledByAdminEmail", null);
        SetProperty(row, "DisabledReason", null);
        return row;
    }

    private static Type GetSubscriptionRowType()
    {
        var type = typeof(SupabaseAdminManagementService).GetNestedType(
            "SubscriptionRow",
            BindingFlags.NonPublic);

        Assert.IsNotNull(type);
        return type;
    }

    private static Type GetSubscriberRowType()
    {
        var type = typeof(SupabaseAdminManagementService).GetNestedType(
            "SubscriberRow",
            BindingFlags.NonPublic);

        Assert.IsNotNull(type);
        return type;
    }

    private static Type GetSubscriptionRecoveryRowType()
    {
        var type = typeof(SupabaseAdminManagementService).GetNestedType(
            "SubscriptionRecoveryRow",
            BindingFlags.NonPublic);

        Assert.IsNotNull(type);
        return type;
    }

    private static object CreateRevenueEvents(params object[] rows)
    {
        var rowType = GetRevenueEventRowType();
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
        foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static object CreateRevenueEvent(
        DateTimeOffset receivedAt,
        decimal amountInCents,
        string eventType = "charge.success",
        string? providerPaymentId = null,
        string? providerTransactionId = null,
        string eventStatus = "success",
        string? customerId = null,
        string? customerEmail = null,
        string? authorizationCode = null,
        string? subscriptionCode = null)
    {
        var rowType = GetRevenueEventRowType();
        var row = Activator.CreateInstance(rowType)!;
        SetProperty(row, "Provider", "paystack");
        SetProperty(row, "EventType", eventType);
        SetProperty(row, "EventStatus", eventStatus);
        SetProperty(row, "ReceivedAt", receivedAt);
        SetProperty(row, "ProviderPaymentId", providerPaymentId);
        SetProperty(row, "ProviderTransactionId", providerTransactionId);
        SetProperty(
            row,
            "Payload",
            JsonSerializer.Deserialize<JsonElement>($$"""
            {
              "data": {
                "amount": {{amountInCents}},
                "paid_at": "{{receivedAt:O}}",
                "reference": "{{providerTransactionId ?? providerPaymentId ?? Guid.NewGuid().ToString("N")}}",
                "authorization": { "authorization_code": {{JsonSerializer.Serialize(authorizationCode)}} },
                "subscription": { "subscription_code": {{JsonSerializer.Serialize(subscriptionCode)}} },
                "customer": {
                  "id": "{{customerId ?? Guid.NewGuid().ToString("N")}}",
                  "email": "{{customerEmail ?? "customer@shink.dev"}}"
                }
              }
            }
            """));
        return row;
    }

    private static Type GetRevenueEventRowType()
    {
        var type = typeof(SupabaseAdminManagementService).GetNestedType(
            "RevenueEventRow",
            BindingFlags.NonPublic);

        Assert.IsNotNull(type);
        return type;
    }

    private static object CreateEmptyTierDetails()
    {
        var rowType = typeof(SupabaseAdminManagementService).GetNestedType(
            "SubscriptionTierRow",
            BindingFlags.NonPublic);

        Assert.IsNotNull(rowType);
        return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), rowType))!;
    }

    private static object CreateWordPressRevenueSnapshot(string periodKey, int sales, decimal revenue)
    {
        var snapshotType = typeof(SupabaseAdminManagementService).GetNestedType(
            "WordPressSubscriberReportsRpcSnapshot",
            BindingFlags.NonPublic);
        var metricType = typeof(SupabaseAdminManagementService).GetNestedType(
            "WordPressSalesRevenueRpcMetric",
            BindingFlags.NonPublic);

        Assert.IsNotNull(snapshotType);
        Assert.IsNotNull(metricType);

        var snapshot = Activator.CreateInstance(snapshotType)!;
        var metric = Activator.CreateInstance(metricType)!;
        SetProperty(snapshot, "HasWordPressData", true);
        SetProperty(metric, "PeriodKey", periodKey);
        SetProperty(metric, "Sales", sales);
        SetProperty(metric, "Revenue", revenue);

        var metrics = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(metricType))!;
        metrics.Add(metric);
        SetProperty(snapshot, "SalesAndRevenue", metrics);
        return snapshot;
    }

    private static void SetProperty(object target, string propertyName, object? value)
    {
        var property = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.IsNotNull(property);
        property.SetValue(target, value);
    }
}
