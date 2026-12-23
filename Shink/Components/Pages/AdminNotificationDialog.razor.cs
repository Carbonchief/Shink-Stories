using Microsoft.AspNetCore.Components;
using MudBlazor;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminNotificationDialog
{
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ILogger<AdminNotificationDialog> Logger { get; set; } = null!;
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter, EditorRequired] public AdminNotificationKind Kind { get; set; }
    [Parameter, EditorRequired] public Guid ItemId { get; set; }
    [Parameter, EditorRequired] public string ItemTitle { get; set; } = "";
    [Parameter] public string? ImageUrl { get; set; }
    [Parameter] public AdminNotificationEntry? Scheduled { get; set; }

    private readonly Guid _requestId = Guid.NewGuid();
    private AdminNotificationSchedule _schedule = new();
    private string _title = "";
    private string _message = "";
    private string? _error;
    private bool _testing;
    private bool _submitting;
    private bool Busy => _submitting || _testing;
    private bool CanSubmit => !Busy && AdminNotificationRequest.IsValidText(_title, _message)
        && _schedule.TryGetScheduledFor(out _);
    private string KindLabel => Kind switch
    {
        AdminNotificationKind.Story => T("Storie", "Story"),
        AdminNotificationKind.Playlist => T("Speellys", "Playlist"),
        _ => T("Produk", "Product")
    };

    private string SubmitLabel => (Scheduled is not null, _schedule.Later) switch
    {
        (true, _) => _submitting ? T("Stoor…", "Saving…") : T("Stoor veranderinge", "Save changes"),
        (_, true) => _submitting ? T("Skeduleer…", "Scheduling…") : T("Skeduleer", "Schedule"),
        _ => _submitting ? T("Stuur…", "Sending…") : T("Stuur aan almal", "Send to all")
    };

    internal static async Task<DialogResult?> OpenAsync(IDialogService dialogs, string label, string? email,
        string language, AdminNotificationKind kind, Guid itemId, string itemTitle, string? imageUrl,
        AdminNotificationEntry? scheduled = null)
    {
        var parameters = new DialogParameters<AdminNotificationDialog>
        {
            { d => d.AdminEmail, email },
            { d => d.LanguageCode, language },
            { d => d.Kind, kind },
            { d => d.ItemId, itemId },
            { d => d.ItemTitle, itemTitle },
            { d => d.ImageUrl, imageUrl },
            { d => d.Scheduled, scheduled }
        };
        var dialog = await dialogs.ShowAsync<AdminNotificationDialog>(label, parameters,
            new DialogOptions
            {
                MaxWidth = MaxWidth.Medium, FullWidth = true, BackdropClick = false, CloseOnEscapeKey = false,
                BackgroundClass = "notification-backdrop"
            });
        return await dialog.Result;
    }

    protected override void OnInitialized()
    {
        if (Scheduled is { } entry)
        {
            _title = entry.Title;
            _message = entry.Message;
            _schedule = AdminNotificationSchedule.ForEdit(entry.ScheduledFor);
            return;
        }
        _title = ItemTitle.Trim();
        _message = Kind switch
        {
            AdminNotificationKind.Story => "Luister vandag na dié storie.",
            AdminNotificationKind.Playlist => "Ontdek die stories in dié speellys.",
            _ => "Beskikbaar in die Schink-winkel."
        };
    }

    private async Task SubmitAsync()
    {
        if (Busy || !AdminNotificationRequest.IsValidText(_title, _message)) return;
        if (!_schedule.TryGetScheduledFor(out var scheduledFor) || (Scheduled is not null && !scheduledFor.HasValue))
            return;

        _error = null;
        _submitting = true;
        try
        {
            if (Scheduled is { } entry)
            {
                var edit = new AdminNotificationEdit(entry.RequestId, entry.Revision, _title.Trim(), _message.Trim(), scheduledFor!.Value);
                if (await Management.EditManualNotificationAsync(AdminEmail, edit))
                    Dialog.Close(DialogResult.Ok(true));
                else
                    _error = T("Kon nie die veranderinge stoor nie. Die kennisgewing of item het moontlik verander. Maak die venster toe om die lys te verfris.",
                        "Could not save. The notification or item may have changed or already been queued. Close this window to refresh the list.");
                return;
            }
            var request = new AdminNotificationRequest(_requestId, Kind, ItemId, ItemTitle, _title.Trim(), _message.Trim(), scheduledFor);
            if (await Management.QueueManualNotificationAsync(AdminEmail, request))
                Dialog.Close(DialogResult.Ok(scheduledFor.HasValue));
            else
                _error = T("Kontroleer die tyd en of die item nog beskikbaar is. ’n Speellys moet gepubliseerde stories bevat.",
                    "Check the time and that the item is still available. Playlists need published stories.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not confirm manual notification {RequestId}", Scheduled?.RequestId ?? _requestId);
            _error = T("Kon nie bevestig nie. Probeer weer hier of kyk onder Kennisgewings.",
                "Could not confirm the request. Retry here or check Notifications.");
        }
        finally { _submitting = false; }
    }

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
}
