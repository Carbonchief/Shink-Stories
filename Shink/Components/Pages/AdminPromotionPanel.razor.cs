using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using MudBlazor;
using Shink.Components.Content;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminPromotionPanel : IDisposable
{
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ILogger<AdminPromotionPanel> Logger { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter, EditorRequired] public Func<Guid, IBrowserFile, string, Task<string>> UploadImageAsync { get; set; } = null!;

    private static readonly int[] Limits = [1, 2, 3, 0];
    private const string InputId = "promotion-artwork";
    private PromotionSettings? _saved;
    private IBrowserFile? _file;
    private string? _preview, _error;
    private string _description = "", _link = "", _image = "";
    private Guid _id;
    private bool _home, _luister, _winkel, _enabled, _busy, _conflict, _loading;
    private int _limit;
    private bool _scheduled;
    private string _start = "", _end = "";
    private DateTimeOffset? Start => _scheduled ? PromotionSchedule.Parse(_start) : null;
    private DateTimeOffset? End => _scheduled ? PromotionSchedule.Parse(_end) : null;
    private CancellationTokenSource? _statusRefresh;

    private string? ScheduleError => !_scheduled ? null
        : Start is null || End is null ? T("Kies ’n begin- en einddatum met tye.", "Choose both dates and times.")
        : End <= Start ? T("Die eindtyd moet ná die begintyd wees.", "End must be after start.")
        : _enabled && End <= DateTimeOffset.UtcNow ? T("Kies ’n eindtyd in die toekoms.", "Choose a future end time.")
        : null;

    private string StatusLabel(PromotionStatus status) => status switch
    {
        PromotionStatus.Scheduled => T("Geskeduleer", "Scheduled"),
        PromotionStatus.Active => T("Aktief", "Active"),
        PromotionStatus.Ended => T("Verstreke", "Ended"),
        _ => T("Af", "Off")
    };

    private WebsitePromotion Draft => new(_id, _image, _description.Trim(), _link.Trim(), _home, _luister, _winkel, _limit, _enabled)
    {
        StartsAt = Start,
        EndsAt = End
    };
    private bool Changed => _scheduled != _saved?.Promotion.StartsAt.HasValue || Draft != _saved?.Promotion;
    private bool ValidLink => WebsitePromotion.IsDestination(_link.Trim());
    private bool Ready => _preview is not null && !string.IsNullOrWhiteSpace(_description) && ValidLink && (_home || _luister || _winkel);
    private bool CanSave => !_busy && !_conflict && Ready && ScheduleError is null && Changed;
    private string SaveLabel => (_enabled, _saved?.Promotion.Enabled) switch
    {
        (true, _) when _scheduled && Start > DateTimeOffset.UtcNow => T("Skeduleer promosie", "Schedule pop-up"),
        (true, true) when _saved.Promotion.StatusAt(DateTimeOffset.UtcNow) != PromotionStatus.Active =>
            T("Aktiveer nou", "Activate now"),
        (true, false) => T("Aktiveer promosie", "Activate pop-up"),
        (false, true) => T("Skakel promosie af", "Turn off pop-up"),
        (false, _) => T("Stoor konsep", "Save draft"),
        _ => T("Stoor veranderinge", "Save changes")
    };

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _loading = true;
        _error = null;
        try
        {
            SetSaved(await Management.GetPromotionSettingsAsync(AdminEmail));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load promotion.");
            _error = T("Kon nie die promosie laai nie.", "Could not load the promotion.");
        }
        finally { _loading = false; }
    }

    private void SetSaved(PromotionSettings settings)
    {
        _saved = settings;
        Reset();
        CancelStatusRefresh();
        if (settings.Promotion.Enabled && settings.Promotion.EndsAt > DateTimeOffset.UtcNow)
        {
            _statusRefresh = new CancellationTokenSource();
            _ = RefreshStatusAsync(settings, _statusRefresh.Token);
        }
    }

    // The admin tab stays mounted, so refresh its status at both boundaries.
    private async Task RefreshStatusAsync(PromotionSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var boundary in new[] { settings.Promotion.StartsAt, settings.Promotion.EndsAt })
            {
                while (boundary - DateTimeOffset.UtcNow is TimeSpan delay && delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay + TimeSpan.FromMilliseconds(1), cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void CancelStatusRefresh()
    {
        _statusRefresh?.Cancel();
        _statusRefresh?.Dispose();
        _statusRefresh = null;
    }

    public void Dispose() => CancelStatusRefresh();

    private void Reset()
    {
        var value = _saved!.Promotion;
        _scheduled = value.StartsAt.HasValue || value.EndsAt.HasValue;
        _start = PromotionSchedule.Format(value.StartsAt);
        _end = PromotionSchedule.Format(value.EndsAt);
        (_id, _image, _description, _link, _home, _luister, _winkel, _limit, _enabled) = value;
        _file = null;
        _preview = WebsitePromotion.IsDestination(_image) ? StoryItem.RewriteImagePathForBrowser(_image) : null;
        _conflict = false;
        _error = null;
    }

    private async Task SelectFileAsync(InputFileChangeEventArgs args)
    {
        if (_busy) return;
        _busy = true;
        _error = null;
        try
        {
            var file = args.File;
            var preview = file.Size is > 0 and <= Admin.MaxImageUploadBytes && Admin.IsSupportedImageFile(file)
                ? await AdminImagePreview.CreateAsync(JS, InputId, Logger) : null;
            if (preview is null)
            {
                _file = null;
                _id = _saved!.Promotion.Id;
                _image = _saved.Promotion.ImagePath;
                _preview = WebsitePromotion.IsDestination(_image) ? StoryItem.RewriteImagePathForBrowser(_image) : null;
                _error = T("Kies ’n geldige JPG-, PNG- of WebP-prent van hoogstens 10 MB.",
                    "Choose a valid JPG, PNG or WebP image up to 10 MB.");
                return;
            }
            _file = file;
            _preview = preview;
            _id = Guid.NewGuid();
            _image = "";
        }
        finally { _busy = false; }
    }

    private async Task SaveAsync()
    {
        if (!CanSave || _saved is null) return;
        _busy = true;
        _error = null;
        try
        {
            if (_file is not null)
            {
                if (!await Management.IsAdminAsync(AdminEmail)) throw new UnauthorizedAccessException();
                _image = await UploadImageAsync(_id, _file, InputId);
                _file = null;
            }
            var result = await Management.SavePromotionAsync(AdminEmail, Draft, _saved.UpdatedAt);
            if (result is null)
            {
                _conflict = true;
                _error = T("Die promosie het verander. Herlaai die jongste weergawe.",
                    "This promotion changed elsewhere. Reload the latest version.");
                return;
            }
            SetSaved(result);
            Snackbar.Add(result.Promotion.StatusAt(DateTimeOffset.UtcNow) switch
            {
                PromotionStatus.Scheduled => T("Promosie geskeduleer.", "Pop-up scheduled."),
                PromotionStatus.Active => T("Promosie is aktief.", "Pop-up is active."),
                _ => T("Promosie gestoor. Dit is afgeskakel.", "Saved. The pop-up is off.")
            }, Severity.Success);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not save promotion.");
            _error = T("Kon nie die promosie stoor nie. Probeer weer.", "Could not save the promotion. Try again.");
        }
        finally { _busy = false; }
    }

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
}
