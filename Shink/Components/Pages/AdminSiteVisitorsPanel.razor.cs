using System.Globalization;
using Microsoft.AspNetCore.Components;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminSiteVisitorsPanel
{
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";

    private string _preset = "30", _metric = "visitors";
    private DateOnly? _from, _through;
    private AdminAnalyticsPeriod _applied = AdminAnalyticsPeriod.EndingToday(30);
    private string? _admin;
    private AdminSiteVisitorsReport? _report;
    private CancellationTokenSource? _request;
    private bool _loading, _error, _allLandings;
    private List<(DateOnly Day, SiteTraffic Traffic)> _points = [];
    private bool ValidDates => _from.HasValue && _through.HasValue && _from <= _through;
    private bool Monthly => _applied.Through.DayNumber - _applied.From.DayNumber >= 90;
    private CultureInfo Culture => CultureInfo.GetCultureInfo(LanguageCode == "en" ? "en-ZA" : "af-ZA");
    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string N(long n) => n.ToString("N0", Culture);
    private string DateLabel(DateOnly d) => d.ToString("d MMM yyyy", Culture);
    private string BucketLabel(DateOnly d) => d.ToString(Monthly ? "MMM yyyy" : "d MMM", Culture);
    private string Rate(long part, long total) => total == 0 ? "—" : ((double)part / total).ToString("P1", Culture);
    private static string BarWidth(long n, long total) => FormattableString.Invariant($"width:{(total == 0 ? 0 : n * 100d / total):0.##}%");
    private IEnumerable<(string Label, long Count)> Outcomes(SiteVisitOutcomes counts) =>
        [(T("Twee of meer bladsye", "Two or more pages"), counts.Browsed),
         (T("Een bladsy · minstens 10 s", "One page · at least 10s"), counts.Longer),
         (T("Een bladsy · vertrek binne 10 s", "One page · exit under 10s"), counts.QuickExits),
         (T("Een bladsy · tyd onbekend", "One page · timing unknown"), counts.Untimed)];
    private string PageLabel(string section) => section switch
    {
        "/" => T("Tuisblad", "Home"),
        "/luister" => T("Luisterkatalogus", "Listening catalogue"),
        "/luister/*" => T("Storiebladsye", "Story pages"),
        "/luister/speellys/*" => T("Speellyste", "Playlists"),
        "/winkel" => T("Winkel", "Shop"),
        "/winkel/produk/*" => T("Produkbladsye", "Product pages"),
        "/blog/*" => T("Blogartikels", "Blog posts"),
        "/veldtog/*" => T("Veldtogbladsye", "Campaign pages"),
        "/teken-op" => T("Registreer", "Sign up"),
        "/teken-in" => T("Teken in", "Sign in"),
        "/opsies" => T("Intekenopsies", "Plans"),
        "other" => T("Ander bladsye", "Other pages"),
        _ => section
    };
    private long Value(SiteTraffic traffic) => _metric == "views" ? traffic.Pageviews : traffic.Visitors;
    private long ChartMax => Math.Max(1, _metric == "views" ? _peakViews : _peakVisitors);
    private long _peakViews, _peakVisitors;
    private string PointY((DateOnly Day, SiteTraffic Traffic) point) =>
        (119 - 118d * Value(point.Traffic) / ChartMax).ToString("0.##", CultureInfo.InvariantCulture);
    private string Coordinates => string.Join(' ', _points.Select((p, i) =>
        FormattableString.Invariant($"{600d * i / Math.Max(1, _points.Count - 1):0.##},{PointY(p)}")));
    private string TrendDescription => $"{(_metric == "views" ? T("Bladsybesigtigings", "Pageviews") : T("Unieke besoekers", "Unique visitors"))} · {DateLabel(_applied.From)} – {DateLabel(_applied.Through)}";

    protected override async Task OnParametersSetAsync()
    {
        if (string.Equals(AdminEmail, _admin, StringComparison.OrdinalIgnoreCase)) return;
        _admin = AdminEmail;
        _request?.Cancel();
        _report = null;
        if (string.IsNullOrWhiteSpace(_admin)) return;
        _from = _applied.From;
        _through = _applied.Through;
        await LoadAsync(false);
    }

    private Task SelectPeriodAsync()
    {
        if (_preset == "custom") return Task.CompletedTask;
        var period = AdminAnalyticsPeriod.EndingToday(_preset == "90" ? 90 : _preset == "7" ? 7 : 30);
        if (_preset == "last")
        {
            var first = new DateOnly(period.Through.Year, period.Through.Month, 1);
            period = new(first.AddMonths(-1), first.AddDays(-1));
        }
        (_from, _through) = (period.From, period.Through);
        return ApplyDatesAsync();
    }

    private Task ApplyDatesAsync()
    {
        if (!ValidDates) return Task.CompletedTask;
        _applied = new(_from!.Value, _through!.Value);
        return LoadAsync(false);
    }

    public Task RefreshAsync() => LoadAsync(true);

    private async Task LoadAsync(bool refresh)
    {
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        _error = false;
        _loading = true;
        _report = null;
        _allLandings = false;
        StateHasChanged();
        try
        {
            var report = await AdminService.GetSiteVisitorsAsync(_admin, _applied.From, _applied.Through, refresh, request.Token);
            if (request.IsCancellationRequested) return;
            _report = report;
            _points = [];
            if (report is null || (report.Traffic.Pageviews == 0 && report.Outcomes.Visits == 0)) return;
            var first = Monthly ? new DateOnly(report.From.Year, report.From.Month, 1) : report.From;
            var last = Monthly ? new DateOnly(report.Through.Year, report.Through.Month, 1) : report.Through;
            for (var day = first; ; day = Monthly ? day.AddMonths(1) : day.AddDays(1))
            {
                _points.Add((day, report.Trend.GetValueOrDefault(day) ?? new(0, 0)));
                if (day == last) break;
            }
            _peakViews = _points.Max(p => p.Traffic.Pageviews);
            _peakVisitors = _points.Max(p => p.Traffic.Visitors);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCancellationRequested) return;
            Logger.LogWarning(error, "Could not load site visitor analytics.");
            _error = true;
        }
        finally
        {
            if (_request == request)
            {
                _loading = false;
                _request = null;
                StateHasChanged();
            }
        }
    }

    public void Dispose()
    {
        _request?.Cancel();
        _request = null;
    }
}
