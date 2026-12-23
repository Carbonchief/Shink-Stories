using Microsoft.AspNetCore.Components;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminNotificationPicker
{
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ILogger<AdminNotificationPicker> Logger { get; set; } = null!;
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter, EditorRequired] public EventCallback<AdminNotificationTarget> Selected { get; set; }
    [Parameter] public bool Disabled { get; set; }

    private IReadOnlyList<AdminNotificationTarget>? _targets;
    private HashSet<(AdminNotificationKind, string)> _duplicates = [];
    private readonly HashSet<Guid> _missingImages = [];
    private AdminNotificationKind _kind = AdminNotificationKind.Story;
    private string _search = "";
    private bool _failed;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _targets = await Management.GetManualNotificationTargetsAsync(AdminEmail);
            _duplicates = _targets.GroupBy(t => (t.Kind, t.Title)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load notification targets");
            _failed = true;
        }
    }

    private void SelectKind(AdminNotificationKind kind)
    {
        if (_kind == kind) return;
        _kind = kind;
        _search = "";
    }

    private string T(string af, string en) => LanguageCode == "en" ? en : af;
    private string SearchLabel => T("Soek volgens titel", "Search by title");
    private string Label(AdminNotificationKind kind) => kind switch
    {
        AdminNotificationKind.Story => T("Stories", "Stories"),
        AdminNotificationKind.Playlist => T("Speellyste", "Playlists"),
        _ => T("Produkte", "Products")
    };

    private static string Icon(AdminNotificationKind kind) => kind switch
    {
        AdminNotificationKind.Story => "fa-book-open",
        AdminNotificationKind.Playlist => "fa-list",
        _ => "fa-bag-shopping"
    };
}
