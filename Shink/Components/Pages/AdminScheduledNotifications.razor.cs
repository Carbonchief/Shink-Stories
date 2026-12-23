using Microsoft.AspNetCore.Components;
using MudBlazor;
using Shink.Components.Content;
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

    protected override Task OnInitializedAsync() => RefreshAsync();

    private Task RefreshAsync() => LoadAsync();

    private Task EditAsync(AdminNotificationEntry entry) => LoadAsync(async () =>
    {
        var kind = Enum.Parse<AdminNotificationKind>(entry.Kind, ignoreCase: true);
        var image = string.IsNullOrWhiteSpace(entry.ImagePath) ? null : StoryItem.RewriteImagePathForBrowser(entry.ImagePath);
        var result = await AdminNotificationDialog.OpenAsync(Dialogs, T("Wysig geskeduleerde kennisgewing", "Edit scheduled notification"),
            AdminEmail, LanguageCode, kind, entry.ItemId, entry.ItemTitle, image, entry);
        if (result is { Canceled: false })
            Snackbar.Add(T("Geskeduleerde kennisgewing gestoor.", "Scheduled notification saved."), Severity.Success);
    });

    private Task DeleteAsync(AdminNotificationEntry entry) => LoadAsync(async () =>
    {
        var confirm = await Dialogs.ShowMessageBoxAsync(T("Verwyder geskeduleerde kennisgewing?", "Delete scheduled notification?"),
            $"{entry.Title} · {LocalTime(entry)} (UTC+2). " + T("Die kennisgewing sal nie gestuur word nie. Jy kan dit nie ongedaan maak nie.",
                "This notification won’t be sent. You can’t undo this."),
            yesText: T("Verwyder", "Delete"), cancelText: T("Behou", "Keep"));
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

    private static string LocalTime(AdminNotificationEntry entry) =>
        entry.ScheduledFor.ToOffset(AdminNotificationSchedule.SouthAfricaOffset).ToString("yyyy-MM-dd HH:mm");

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string KindLabel(string kind) => kind switch
    {
        "story" => T("Storie", "Story"),
        "playlist" => T("Speellys", "Playlist"),
        _ => T("Produk", "Product")
    };
}
