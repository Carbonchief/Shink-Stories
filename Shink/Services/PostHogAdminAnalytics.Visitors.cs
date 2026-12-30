using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Shink.Services;

public sealed record SiteTraffic(long Visitors, long Pageviews);
public sealed record SiteVisitOutcomes(long Visits, long Browsed, long QuickExits, long Longer, long Untimed);
public sealed record AdminSiteVisitorsReport(DateOnly From, DateOnly Through, SiteTraffic Traffic,
    IReadOnlyDictionary<DateOnly, SiteTraffic> Trend, IReadOnlyDictionary<string, SiteTraffic> Destinations, IReadOnlyDictionary<string, SiteTraffic> TopContent,
    SiteVisitOutcomes Outcomes, IReadOnlyDictionary<string, SiteVisitOutcomes> Landings, VisitorMembership? Membership = null);

public sealed partial class SupabaseAdminManagementService
{
    public async Task<AdminSiteVisitorsReport?> GetSiteVisitorsAsync(string? adminEmail, DateOnly from, DateOnly through,
        bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (from > through) throw new ArgumentOutOfRangeException(nameof(through));
        var context = await TryCreateAdminOperationContextAsync(adminEmail, cancellationToken, throwOnLookupFailure: true)
            ?? throw new UnauthorizedAccessException();
        return await postHogAdminAnalytics.GetSiteVisitorsAsync(new(from, through), forceRefresh, async (total, visitors) =>
        {
            if (visitors.Count == 0) return new VisitorMembership(0, 0, total);
            var inputs = await ReadFinancialReportInputsAsync(context.BaseUri, context.ApiKey, null, cancellationToken);
            return AdminSubscriptionAnalytics.Classify(total, visitors, GetReportSubscriberEmails(inputs.Subscribers),
                PaidHistory(inputs.Subscriptions));
        }, cancellationToken);
    }
}

public sealed partial class PostHogAdminAnalytics
{
    internal async Task<AdminSiteVisitorsReport?> GetSiteVisitorsAsync(AdminAnalyticsPeriod period, bool forceRefresh,
        Func<long, List<(string Email, DateTimeOffset At)>, Task<VisitorMembership>> classify, CancellationToken token)
    {
        if (!IsConfigured) return null;
        if (!TryGetEndpoint(out var endpoint)) throw new InvalidOperationException("Invalid PostHog query configuration.");
        var key = (typeof(AdminSiteVisitorsReport), endpoint, period);
        if (!forceRefresh && cache.TryGetValue<AdminSiteVisitorsReport>(key, out var cached)) return cached;

        var traffic = QueryAsync(endpoint, "Admin website traffic", TrafficQuery(period), forceRefresh, token);
        var visits = QueryAsync(endpoint, "Admin website visit outcomes", VisitsQuery(period), forceRefresh, token);
        await Task.WhenAll(traffic, visits);
        var report = ParseVisitors(period, await traffic, await visits);
        if (report.Traffic.Visitors > 0)
        {
            try
            {
                // Keep identifiers out of the cached report. Count each PostHog person once,
                // using their most recent identified public pageview in this period.
                var identified = new List<(string, DateTimeOffset)>();
                const int size = ResultLimit - 1;
                for (var offset = 0; offset < report.Traffic.Visitors; offset += size)
                {
                    var rows = await QueryAsync(endpoint, "Admin visitor membership", IdentifiedQuery(period, offset, size), forceRefresh, token);
                    foreach (var row in rows)
                    {
                        if (row.Length != 2 || row[0].GetString() is not { } email) throw new JsonException();
                        identified.Add((email, DateTimeOffset.FromUnixTimeSeconds(row[1].GetInt64())));
                    }
                    if (rows.Length < size) break;
                }
                report = report with { Membership = await classify(report.Traffic.Visitors, identified) };
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("Visitor membership lookup failed ({Reason}).", ex.GetType().Name);
            }
        }
        return cache.Set(key, report, TimeSpan.FromMinutes(2));
    }

    private const string PublicWeb = """
        properties.$host IN ('www.schink.co.za','schink.co.za')
        AND coalesce(toString(properties.environment), '') != 'production_qa'
        AND coalesce(toString(properties.app), '') != 'schink_stories_mobile'
        AND startsWith(page_path, '/')
        AND NOT match(page_path, '^/(admin|skool-admin|api|auth|_blazor|_framework)(/|$)')
        """;

    // Keep private path segments, search text and URL parameters out of the report.
    private const string PathExpression = """
        if(startsWith(raw_path, '/') AND replaceRegexpOne(raw_path,'/+$','') = '', '/', replaceRegexpOne(raw_path,'/+$',''))
        """;
    private const string SectionExpression = """
        multiIf(page_path = '/', '/',
            startsWith(page_path,'/luister/speellys/'), '/luister/speellys/*',
            startsWith(page_path,'/luister/') OR startsWith(page_path,'/gratis/'), '/luister/*',
            startsWith(page_path,'/winkel/produk/'), '/winkel/produk/*',
            startsWith(page_path,'/blog/'), '/blog/*',
            startsWith(page_path,'/veldtog/'), '/veldtog/*',
            page_path IN ('/luister','/gratis','/winkel','/winkel/mandjie','/winkel/afreken','/opsies',
                '/teken-op','/teken-in','/kry-toegang','/soek','/karakters','/my-stories','/blog','/meer-oor-ons',
                '/skoolopsies','/resources','/hulpbronne','/intekening-en-betaling'), page_path, 'other')
        """;

    private static string Utc(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    internal static string IdentifiedQuery(AdminAnalyticsPeriod period, int offset, int size) => $"""
        SELECT argMax(distinct_id, tuple(timestamp, uuid)), toUnixTimestamp(max(timestamp))
        FROM (
            SELECT person_id, distinct_id, timestamp, uuid,
                lower(replaceRegexpOne(coalesce(toString(properties.$pathname), ''), '[?#].*$', '')) AS raw_path,
                {PathExpression} AS page_path
            FROM events WHERE timestamp >= toDateTime('{Utc(period.FromUtc)}','UTC')
                AND timestamp < toDateTime('{Utc(period.ToExclusiveUtc)}','UTC')
                AND event = '$pageview' AND {PublicWeb} AND position(distinct_id, '@') > 1
        ) GROUP BY person_id ORDER BY person_id LIMIT {size} OFFSET {offset}
        """;

    internal static string TrafficQuery(AdminAnalyticsPeriod period)
    {
        var localDay = $"toDate(toTimeZone(timestamp, '{AdminAnalyticsPeriod.TimeZoneId}'))";
        var bucketDay = period.Through.DayNumber - period.From.DayNumber >= 90 ? $"toStartOfMonth({localDay})" : localDay;
        return $"""
            SELECT scope,label,visitors,pageviews FROM (
                SELECT bucket.1 AS scope, bucket.2 AS label, uniqExact(person_id) AS visitors, count() AS pageviews,
                    row_number() OVER (PARTITION BY scope ORDER BY pageviews DESC,label) AS position_in_group
                FROM (
                    SELECT person_id, lower(replaceRegexpOne(coalesce(toString(properties.$pathname), ''), '[?#].*$', '')) AS raw_path,
                        {PathExpression} AS page_path,
                        arrayJoin([('total','all'),('date',toString({bucketDay})),('page',{SectionExpression}),
                            ('content',if(match(page_path,'^/(luister|gratis|blog|winkel/produk)/[a-z0-9][a-z0-9-]*$'),page_path,''))]) AS bucket
                    FROM events WHERE timestamp >= toDateTime('{Utc(period.FromUtc)}','UTC')
                        AND timestamp < toDateTime('{Utc(period.ToExclusiveUtc)}','UTC') AND event = '$pageview' AND {PublicWeb}
                ) WHERE bucket.2 != '' GROUP BY scope,label
            ) WHERE scope != 'content' OR position_in_group <= 8 ORDER BY scope,pageviews DESC,label LIMIT {ResultLimit}
            """;
    }

    internal static string VisitsQuery(AdminAnalyticsPeriod period) => $"""
        SELECT bucket.1 AS scope, bucket.2 AS label, count() AS visits,
            countIf(outcome = 'browse') AS browsed, countIf(outcome = 'quick') AS quick,
            countIf(outcome = 'longer') AS longer, countIf(outcome = 'untimed') AS untimed
        FROM (
            SELECT arrayJoin([('total','all'),('landing',entry_section)]) AS bucket,
                multiIf(page_count > 1, 'browse', dateDiff('millisecond', first_view, last_signal) >= 10000, 'longer',
                    leaves > 0 AND last_leave >= last_view, 'quick', 'untimed') AS outcome
            FROM (
                SELECT visit_id, minIf(timestamp,event = '$pageview') AS first_view,
                    maxIf(timestamp,event = '$pageview') AS last_view, max(timestamp) AS last_signal,
                    countIf(event = '$pageleave') AS leaves, maxIf(timestamp,event = '$pageleave') AS last_leave,
                    uniqExactIf(page_path,event = '$pageview') AS page_count,
                    argMinIf(section,tuple(timestamp,uuid),event = '$pageview') AS entry_section
                FROM (
                    SELECT properties.$session_id AS visit_id, event, timestamp, uuid,
                        lower(replaceRegexpOne(coalesce(toString(properties.$pathname), ''), '[?#].*$', '')) AS raw_path,
                        {PathExpression} AS page_path,
                        {SectionExpression} AS section
                    FROM events WHERE timestamp >= toDateTime('{Utc(period.FromUtc)}','UTC') - INTERVAL 1 DAY
                        AND timestamp < toDateTime('{Utc(period.ToExclusiveUtc)}','UTC') + INTERVAL 1 DAY
                        AND event IN ('$pageview','$pageleave') AND {PublicWeb}
                        AND notEmpty(toString(properties.$session_id))
                ) GROUP BY visit_id
                HAVING page_count > 0 AND first_view >= toDateTime('{Utc(period.FromUtc)}','UTC')
                    AND first_view < toDateTime('{Utc(period.ToExclusiveUtc)}','UTC')
            )
        ) GROUP BY scope,label ORDER BY scope,visits DESC,label LIMIT {ResultLimit}
        """;

    internal static AdminSiteVisitorsReport ParseVisitors(AdminAnalyticsPeriod period, JsonElement[][] trafficRows, JsonElement[][] visitRows)
    {
        SiteTraffic total = new(0, 0);
        SiteVisitOutcomes outcomes = new(0, 0, 0, 0, 0);
        var dates = new SortedDictionary<DateOnly, SiteTraffic>();
        var pages = new Dictionary<string, SiteTraffic>();
        var content = new Dictionary<string, SiteTraffic>();
        var landings = new Dictionary<string, SiteVisitOutcomes>();
        foreach (var row in trafficRows)
        {
            if (row.Length != 4 || row[1].GetString() is not { } label) throw new JsonException("Invalid website traffic row.");
            var traffic = new SiteTraffic(row[2].GetInt64(), row[3].GetInt64());
            switch (row[0].GetString())
            {
                case "total": total = traffic; break;
                case "date": dates.Add(DateOnly.ParseExact(label, "yyyy-MM-dd", CultureInfo.InvariantCulture), traffic); break;
                case "page": pages.Add(label, traffic); break;
                case "content": content.Add(label, traffic); break;
                default: throw new JsonException("Unknown website traffic group.");
            }
        }
        foreach (var row in visitRows)
        {
            if (row.Length != 7 || row[1].GetString() is not { } label) throw new JsonException("Invalid website visit row.");
            var counts = new SiteVisitOutcomes(row[2].GetInt64(), row[3].GetInt64(), row[4].GetInt64(), row[5].GetInt64(), row[6].GetInt64());
            switch (row[0].GetString())
            {
                case "total": outcomes = counts; break;
                case "landing": landings.Add(label, counts); break;
                default: throw new JsonException("Unknown website visit group.");
            }
        }
        if (pages.Values.Sum(p => p.Pageviews) != total.Pageviews || dates.Values.Sum(p => p.Pageviews) != total.Pageviews ||
            landings.Values.Sum(l => l.Visits) != outcomes.Visits ||
            outcomes.Browsed + outcomes.QuickExits + outcomes.Longer + outcomes.Untimed != outcomes.Visits)
            throw new JsonException("Incomplete website analytics totals.");
        return new(period.From, period.Through, total, dates, pages, content, outcomes, landings);
    }
}
