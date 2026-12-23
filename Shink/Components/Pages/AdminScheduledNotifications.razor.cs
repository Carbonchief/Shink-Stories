using System.Globalization;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminScheduledNotifications
{
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Inject] private IDialogService Dialogs { get; set; } = null!;
    [Inject] private ILogger<AdminScheduledNotifications> Logger { get; set; } = null!;
    private IReadOnlyList<AdminNotificationEntry>? _entries;
    private bool _busy;
    private bool _error;
    private bool _showPicker;
    private int _pickerVersion;

    protected override Task OnInitializedAsync() => RefreshAsync();

    private Task RefreshAsync()
    {
        if (_showPicker) _pickerVersion++;
        return LoadAsync();
    }

    private Task ComposeAsync(AdminNotificationTarget target) => LoadAsync(async () =>
    {
        var result = await AdminNotificationDialog.OpenAsync(Dialogs, T("Nuwe kennisgewing", "New notification"),
            AdminEmail, LanguageCode, target.Kind, target.ItemId, target.Title, Admin.ResolvePreviewImageUrl(target.ImagePath));
        if (result is not { Canceled: false, Data: bool scheduled }) return;
        _showPicker = false;
        Snackbar.Add(scheduled ? T("Kennisgewing geskeduleer.", "Notification scheduled.")
            : T("Kennisgewing in die tou.", "Notification queued."), Severity.Success);
    });

    private Task EditAsync(AdminNotificationEntry entry) => LoadAsync(async () =>
    {
        var kind = Enum.Parse<AdminNotificationKind>(entry.Kind, ignoreCase: true);
        var image = Admin.ResolvePreviewImageUrl(entry.ImagePath);
        var result = await AdminNotificationDialog.OpenAsync(Dialogs, T("Wysig kennisgewing", "Edit notification"),
            AdminEmail, LanguageCode, kind, entry.ItemId, entry.ItemTitle, image, entry);
        if (result is { Canceled: false })
            Snackbar.Add(T("Geskeduleerde kennisgewing gestoor.", "Scheduled notification saved."), Severity.Success);
    });

    private Task DeleteAsync(AdminNotificationEntry entry) => LoadAsync(async () =>
    {
        var confirm = await Dialogs.ShowMessageBoxAsync(T("Verwyder geskeduleerde kennisgewing?", "Delete scheduled notification?"),
            $"“{entry.Title}” · {LocalDate(entry)}, {LocalTime(entry):HH:mm} (UTC+2). " + T("Die kennisgewing sal nie gestuur word nie. Jy kan dit nie ongedaan maak nie.",
                "This notification won’t be sent. You can’t undo this."),
            yesText: T("Verwyder", "Delete"), cancelText: T("Behou", "Keep"),
            options: new DialogOptions { BackgroundClass = "notification-backdrop notification-delete", MaxWidth = MaxWidth.ExtraSmall });
        if (confirm != true) return;
        if (await Management.DeleteManualNotificationAsync(AdminEmail, entry.RequestId, entry.Revision))
            Snackbar.Add(T("Geskeduleerde kennisgewing verwyder.", "Scheduled notification deleted."), Severity.Success);
        else
            Snackbar.Add(T("Niks is verwyder nie. Die kennisgewing het verander of is nie meer hangende nie.",
                "Nothing was deleted. The notification changed or is no longer pending."), Severity.Warning);
    });

    private async Task LoadAsync(Func<Task>? action = null)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (action is not null) await action();
            _entries = await Management.GetManualNotificationsAsync(AdminEmail);
            _error = false;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not update scheduled notifications");
            _error = true;
        }
        finally { _busy = false; }
    }

    private static DateTimeOffset LocalTime(AdminNotificationEntry entry) =>
        entry.ScheduledFor.ToOffset(AdminNotificationSchedule.SouthAfricaOffset);

    private string LocalDate(AdminNotificationEntry entry) =>
        LocalTime(entry).ToString("d MMM yyyy", CultureInfo.GetCultureInfo(T("af-ZA", "en-ZA")));

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string KindLabel(string kind) => kind switch
    {
        "story" => T("Storie", "Story"),
        "playlist" => T("Speellys", "Playlist"),
        _ => T("Produk", "Product")
    };
}
