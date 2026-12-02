using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using MudBlazor;
using Shink.Components.Content;
using Shink.Services;

namespace Shink.Components.Pages;

public partial class AdminLuisterFeaturedImagesDialog
{
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ILogger<AdminLuisterFeaturedImagesDialog> Logger { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter, EditorRequired] public IReadOnlyList<AdminPlaylistRecord> Playlists { get; set; } = [];
    [Parameter, EditorRequired] public Func<Guid, IBrowserFile, string, Task<string>> UploadImageAsync { get; set; } = null!;

    private readonly List<ImageDraft> _drafts = [];
    private AdminLuisterFeaturedImages? _saved;
    private bool _loading = true;
    private bool _saving;
    private bool _conflict;
    private string? _error;
    private bool CanSave => _saved is not null && !_saving && !_conflict &&
        _drafts.All(d => !d.InvalidFile && !d.InvalidLink && (d.File is not null || d.ImagePath.Length > 0) &&
            d.AfterPlaylistId != Guid.Empty && !string.IsNullOrWhiteSpace(d.AltText)) &&
        (_drafts.Any(d => d.File is not null) || !_saved.Images.SequenceEqual(_drafts.Select(d => d.ToImage())));

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _saved = await Management.GetLuisterFeaturedImagesAsync(AdminEmail);
            if (_saved is not null)
            {
                _drafts.AddRange(_saved.Images.Select(image => new ImageDraft
                {
                    Id = image.Id, AfterPlaylistId = image.AfterPlaylistId, ImagePath = image.ImagePath,
                    AltText = image.AltText, LinkUrl = image.LinkUrl, Preview = StoryItem.RewriteImagePathForBrowser(image.ImagePath)
                }));
            }
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Could not load Luister featured images.");
        }

        if (_saved is null)
        {
            _error = T("Kon nie die uitgeligte prente laai nie.", "Could not load featured images.");
        }
        _loading = false;
    }

    private async Task SelectFileAsync(ImageDraft draft, IBrowserFile file)
    {
        draft.File = file;
        draft.InvalidFile = file.Size is <= 0 or > Admin.MaxImageUploadBytes || !Admin.IsSupportedImageFile(file);
        draft.Preview = null;
        if (!draft.InvalidFile)
        {
            var preview = await AdminImagePreview.CreateAsync(JS, draft.InputId, Logger);
            if (ReferenceEquals(draft.File, file)) draft.Preview = preview;
        }
    }

    private async Task SaveAsync()
    {
        if (!CanSave || _saved is null) return;
        _saving = true;
        _error = null;
        try
        {
            if (!await Management.IsAdminAsync(AdminEmail)) throw new UnauthorizedAccessException();
            foreach (var draft in _drafts.Where(d => d.File is not null))
            {
                draft.ImagePath = await UploadImageAsync(draft.Id, draft.File!, draft.InputId);
                draft.File = null;
            }

            var images = _drafts.Select(d => d.ToImage()).ToArray();
            if (await Management.SaveLuisterFeaturedImagesAsync(AdminEmail, _saved.UpdatedAt, images))
            {
                Dialog.Close(DialogResult.Ok(true));
                return;
            }

            _conflict = true;
            _error = T("Die instellings het verander. Maak die venster weer oop om die jongste weergawe te wysig.",
                "The settings have changed. Reopen this dialog to edit the latest version.");
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Could not save Luister featured images.");
            _error = T("Kon nie die uitgeligte prente stoor nie. Probeer weer.", "Could not save featured images. Try again.");
        }
        finally
        {
            _saving = false;
        }
    }

    private string T(string afrikaans, string english) => LanguageCode == "en" ? english : afrikaans;

    private sealed class ImageDraft
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public Guid AfterPlaylistId { get; set; }
        public string AltText { get; set; } = "";
        public string ImagePath { get; set; } = "";
        public string? Preview { get; set; }
        public IBrowserFile? File { get; set; }
        public bool InvalidFile { get; set; }
        public string? LinkUrl { get; set; }
        public bool InvalidLink => !string.IsNullOrWhiteSpace(LinkUrl) && !LandingPageContentValidator.IsSafeLinkUrl(LinkUrl);
        public string InputId => $"luister-feature-{Id:N}";
        public LuisterFeaturedImage ToImage() => new(Id, AfterPlaylistId, ImagePath, AltText.Trim(),
            string.IsNullOrWhiteSpace(LinkUrl) ? null : LinkUrl.Trim());
    }
}
