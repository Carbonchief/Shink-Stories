using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Shink.Services;

internal readonly record struct AdminAnalyticsPeriod(DateOnly From, DateOnly Through)
{
    internal const string TimeZoneId = "Africa/Johannesburg";
    private static readonly TimeZoneInfo ReportTimeZone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    public static AdminAnalyticsPeriod EndingToday(int days)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ReportTimeZone).DateTime);
        return new(today.AddDays(1 - days), today);
    }

    public DateTime FromUtc => TimeZoneInfo.ConvertTimeToUtc(From.ToDateTime(TimeOnly.MinValue), ReportTimeZone);
    public DateTime ToExclusiveUtc => TimeZoneInfo.ConvertTimeToUtc(Through.AddDays(1).ToDateTime(TimeOnly.MinValue), ReportTimeZone);
}

public sealed partial class PostHogAdminAnalytics(
    HttpClient httpClient, IConfiguration configuration, IHostEnvironment environment,
    IMemoryCache cache, ILogger<PostHogAdminAnalytics> logger)
{
    private const int ResultLimit = 1000;
    internal bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["PostHog:QueryApiKey"]);

    private bool TryGetEndpoint([NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = null;
        if (!IsConfigured) return false;
        if (!int.TryParse(configuration["PostHog:QueryProjectId"], out var projectId) || projectId <= 0 ||
            !Uri.TryCreate(configuration["PostHog:QueryHostUrl"], UriKind.Absolute, out var host) ||
            (host.Scheme != Uri.UriSchemeHttps && !(environment.IsDevelopment() && host.IsLoopback && host.Scheme == Uri.UriSchemeHttp)))
        {
            logger.LogWarning("PostHog reporting requires a valid query host and project ID.");
            return false;
        }
        endpoint = new Uri(host, $"/api/projects/{projectId}/query/");
        return true;
    }

    private async Task<JsonElement[][]> QueryAsync(Uri endpoint, string name, string sql, bool forceRefresh, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration["PostHog:QueryApiKey"]?.Trim());
        request.Content = JsonContent.Create(new
        {
            name,
            refresh = forceRefresh ? "force_blocking" : "blocking",
            query = new { kind = "HogQLQuery", query = sql }
        });
        using var response = await httpClient.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<QueryResult>(token);
        return result?.Results is { Length: < ResultLimit } rows ? rows : throw new JsonException("Incomplete PostHog report.");
    }

    private sealed record QueryResult(JsonElement[][]? Results);
}
