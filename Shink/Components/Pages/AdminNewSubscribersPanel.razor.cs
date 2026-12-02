using System.Globalization;
using Microsoft.AspNetCore.Components;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminNewSubscribersPanel
{
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";

    private static readonly string[] Sources = ["website", "app", "unknown"];
    private static readonly string[] Plans = ["free", "paid", "complimentary", "unknown"];
    private static readonly TimeZoneInfo ReportZone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Johannesburg");
    private string _preset = "30", _source = "", _plan = "";
    private DateOnly? _from, _through;
    private DateOnly _appliedFrom, _appliedThrough;
    private string? _loadedFor;
    private CancellationTokenSource? _request;
    private bool _failed, _loading;
    private IReadOnlyList<AdminNewSubscriber>? _rows;
    private IReadOnlyList<AdminNewSubscriber> _filtered = [];
    private Dictionary<(string Source, string Plan), int> _counts = [];
    private DateOnly[] _buckets = [];
    private int[] _bucketCounts = [];
    private string _bucketFormat = "d MMM";
    private int _axisMax, _axisStep, _labelSpacing;
    private bool ValidDates => _from.HasValue && _through.HasValue && _from <= _through;
    private CultureInfo Culture => CultureInfo.GetCultureInfo(LanguageCode == "en" ? "en-ZA" : "af-ZA");
    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string FormatDay(DateOnly day) => day.ToString("d MMM yyyy", Culture);
    private string SourceLabel(string value) => value switch
    {
        "app" => T("Toep", "App"), "website" => T("Webwerf", "Website"), _ => T("Onbekend", "Unknown")
    };
    private string PlanLabel(string value) => value switch
    {
        "paid" => T("Betaalde plan", "Paid plan"), "free" => T("Gratis", "Free"),
        "complimentary" => T("Kostelose toegang", "Complimentary"), _ => T("Onaangeteken", "Unrecorded")
    };
    private string EvidenceLabel(string? evidence) => evidence switch
    {
        "subscription" => T("Intekening het op die registrasiedag begin", "Subscription started on signup day"),
        "free_provisioning" => T("Gratis intekening op die registrasiedag geskep", "Free subscription created on signup day"),
        "paid_checkout" => T("Paystack-betaling by die betaalpunt aangeteken", "Paystack checkout marked paid"),
        "paystack_charge" => T("Betaling deur Paystack bevestig", "Payment confirmed by Paystack"),
        "wordpress_membership" => T("WordPress-lidmaatskap", "WordPress membership"),
        "wordpress_order" => T("Suksesvolle WordPress-lidmaatskapbestelling", "Successful WordPress membership order"),
        "code_redemption" => T("Toegang met ’n kode toegestaan", "Access granted by code redemption"),
        "no_profile" => T("Rekening geregistreer. Geen intekenaarprofiel gevind nie.", "Account registered. No subscriber profile found."),
        "no_signup_plan" => T("Profiel gevind. Geen plan op die registrasiedag bevestig nie.", "Profile found. No plan confirmed on signup day."),
        _ => T("Geen verdere besonderhede beskikbaar nie", "No further details available")
    };

    private string[] VisiblePlans => Plans.Where(plan => string.IsNullOrEmpty(_plan)
        ? plan is "free" or "paid" || Sources.Any(source => _counts.ContainsKey((source, plan)))
        : plan == _plan).ToArray();
    private IEnumerable<string> VisibleSources => Sources.Where(source => string.IsNullOrEmpty(_source) || _source == source);

    protected override async Task OnParametersSetAsync()
    {
        if (string.Equals(_loadedFor, AdminEmail, StringComparison.OrdinalIgnoreCase)) return;
        _loadedFor = AdminEmail;
        _request?.Cancel();
        _rows = null;
        FilterRows();
        if (string.IsNullOrWhiteSpace(AdminEmail)) return;
        if (_appliedFrom != default) await RefreshAsync();
        else await SelectPeriodAsync();
    }

    private void CustomDates() => _preset = "custom";

    private Task SelectPeriodAsync()
    {
        if (_preset == "custom") return Task.CompletedTask;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ReportZone).DateTime);
        var month = new DateOnly(today.Year, today.Month, 1);
        (_from, _through) = _preset switch
        {
            "last" => (month.AddMonths(-1), month.AddDays(-1)),
            "month" => (month, today),
            _ => (today.AddDays(-29), today)
        };
        return ApplyDatesAsync();
    }

    private Task ApplyDatesAsync()
    {
        if (_from is not { } from || _through is not { } through || from > through) return Task.CompletedTask;
        if (from != _appliedFrom || through != _appliedThrough) _rows = null;
        (_appliedFrom, _appliedThrough) = (from, through);
        return RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        _loading = true;
        _failed = false;
        StateHasChanged();
        try
        {
            var rows = await AdminService.GetNewSubscribersAsync(AdminEmail, _appliedFrom, _appliedThrough, request.Token);
            if (request.IsCancellationRequested) return;
            _rows = rows;
            FilterRows();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            Logger.LogWarning(ex, "Could not load the new subscriber report.");
            _rows = null;
            FilterRows();
            _failed = true;
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                _loading = false;
                StateHasChanged();
            }
        }
    }

    private void FilterRows()
    {
        _filtered = (_rows ?? []).Where(row =>
            (string.IsNullOrEmpty(_source) || row.Source == _source) &&
            (string.IsNullOrEmpty(_plan) || row.Plan == _plan)).ToArray();
        _counts = _filtered.CountBy(row => (row.Source, row.Plan)).ToDictionary();
        if (_filtered.Count == 0) return;

        int days = _appliedThrough.DayNumber - _appliedFrom.DayNumber + 1;
        bool daily = days <= 31, yearly = days > 731;
        _bucketFormat = daily ? "d MMM" : yearly ? "yyyy" : "MMM yy";
        DateOnly Bucket(DateOnly day) => daily ? day : new DateOnly(day.Year, yearly ? 1 : day.Month, 1);
        var counts = _filtered.CountBy(row => Bucket(row.Day)).ToDictionary();
        var buckets = new List<DateOnly>();
        for (var day = Bucket(_appliedFrom); ; day = daily ? day.AddDays(1) : yearly ? day.AddYears(1) : day.AddMonths(1))
        {
            buckets.Add(day);
            if (day == Bucket(_appliedThrough)) break;
        }
        _buckets = buckets.ToArray();
        _bucketCounts = _buckets.Select(day => counts.GetValueOrDefault(day)).ToArray();
        var targetStep = Math.Max(1, _bucketCounts.Max() / 4d);
        var magnitude = (int)Math.Pow(10, Math.Floor(Math.Log10(targetStep)));
        _axisStep = new[] { 1, 2, 5, 10 }.First(step => step * magnitude >= targetStep) * magnitude;
        _axisMax = (int)Math.Ceiling((double)_bucketCounts.Max() / _axisStep) * _axisStep;
        _labelSpacing = Math.Max(1, (int)Math.Ceiling(_buckets.Length / 5d));
    }

    public void Dispose()
    {
        _request?.Cancel();
        _request = null;
    }
}
