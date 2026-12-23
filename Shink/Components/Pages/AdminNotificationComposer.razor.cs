using System.Globalization;
using Microsoft.AspNetCore.Components;
using Shink.Services;
using Shink.Shared;

namespace Shink.Components.Pages;

public partial class AdminNotificationComposer
{
    [Inject] private IAdminManagementService Management { get; set; } = null!;
    [Inject] private ILogger<AdminNotificationComposer> Logger { get; set; } = null!;
    [Parameter, EditorRequired] public string? AdminEmail { get; set; }
    [Parameter, EditorRequired] public Guid? ItemId { get; set; }
    [Parameter, EditorRequired] public string ItemTitle { get; set; } = "";
    [Parameter, EditorRequired] public EventCallback<bool> TestingChanged { get; set; }
    [Parameter, EditorRequired] public string Title { get; set; } = "";
    [Parameter, EditorRequired] public EventCallback<string> TitleChanged { get; set; }
    [Parameter, EditorRequired] public string Message { get; set; } = "";
    [Parameter, EditorRequired] public EventCallback<string> MessageChanged { get; set; }
    [Parameter, EditorRequired] public string LanguageCode { get; set; } = "af";
    [Parameter, EditorRequired] public AdminNotificationKind Kind { get; set; }
    [Parameter, EditorRequired] public AdminNotificationSchedule Schedule { get; set; } = null!;
    [Parameter] public EventCallback TimingChanged { get; set; }
    [Parameter] public bool Disabled { get; set; }
    [Parameter] public string? ImageUrl { get; set; }

    private bool _testing;
    private bool _testSucceeded;
    private string? _testFeedback;
    private AdminNotificationTestRequest? _lastTest;
    private bool Busy => Disabled || _testing;
    private bool InvalidTitle => string.IsNullOrWhiteSpace(Title) || Title.Length > AdminNotificationRequest.TitleLimit;
    private bool InvalidMessage => string.IsNullOrWhiteSpace(Message) || Message.Length > AdminNotificationRequest.MessageLimit;
    private bool CanTest => !Busy && !string.IsNullOrWhiteSpace(AdminEmail) && !string.IsNullOrWhiteSpace(ItemTitle)
        && AdminNotificationRequest.IsValidText(Title, Message);

    protected override void OnParametersSet()
    {
        if (_lastTest is { } test && (test.Title != Title || test.Message != Message ||
            test.Kind != Kind || test.ItemId != ItemId || test.ItemTitle != ItemTitle))
        {
            _lastTest = null;
            _testFeedback = null;
        }
    }

    private async Task SendTestAsync()
    {
        if (!CanTest) return;
        // Retry an unconfirmed request with its original ID. A deliberate
        // repeat after success is a new test, independent of the full send.
        var request = _lastTest is not null && !_testSucceeded ? _lastTest :
            new AdminNotificationTestRequest(Guid.NewGuid(), Kind, ItemId, ItemTitle, Title, Message);
        _lastTest = request;
        _testing = true;
        _testSucceeded = false;
        _testFeedback = null;
        try
        {
            await TestingChanged.InvokeAsync(true);
            var result = await Management.SendTestNotificationAsync(AdminEmail, request);
            if (_lastTest != request) return;
            _testSucceeded = result.InboxCreated;
            _testFeedback = result switch
            {
                { AccountUnavailable: true } => T("Geen aktiewe Schink-rekening met jou admin-e-posadres is gevind nie.",
                    "We couldn’t find an enabled Schink account matching your admin email."),
                { InboxCreated: false } => T("Kon nie die toets stuur nie. Kyk of die item nog beskikbaar is.",
                    "Test failed. Check that the item is still available."),
                { PushDevices: 0 } when Kind == AdminNotificationKind.Product =>
                    T("Die toets is in jou inkassie.", "Test added to your inbox."),
                { PushDevices: 0 } => T("Die toets is in jou inkassie. Meld met hierdie rekening by die app aan en laat kennisgewings toe vir push.",
                    "Test added to your inbox. For push, sign in to the app with this account and enable notifications."),
                { PushDevices: 1 } => T("Die toets is in jou inkassie. Push is in die tou vir een toestel.",
                    "Test added to your inbox. Push queued for one device."),
                _ => T($"Die toets is in jou inkassie. Push is in die tou vir {result.PushDevices} toestelle.",
                    $"Test added to your inbox. Push queued for {result.PushDevices} devices.")
            };
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not confirm notification test {RequestId}", request.RequestId);
            _testFeedback = T("Kon nie die toets bevestig nie. Probeer weer hier.",
                "Couldn’t confirm the test. Try again here.");
        }
        finally
        {
            _testing = false;
            await TestingChanged.InvokeAsync(false);
        }
    }

    private string? _failedImage;
    private bool UsePlaceholder => string.IsNullOrWhiteSpace(ImageUrl) || ImageUrl == _failedImage;
    private bool HasPushImage => !UsePlaceholder && (ImageUrl!.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
        || MobilePushArtwork.Resolve(Badge.Type, ImageUrl) is not null);
    private void ImageFailed() => _failedImage = ImageUrl;
    private (string Type, string Label, string Icon) Badge => Kind switch
    {
        AdminNotificationKind.Story => ("story_published", "Nuwe storie", "fa-book-open"),
        AdminNotificationKind.Playlist => ("playlist_featured", "Speellys", "fa-list"),
        _ => ("product_featured", "Winkel", "fa-bag-shopping")
    };
    private string InboxDate => (Schedule.TryGetScheduledFor(out var time) && time.HasValue ? time.Value
        : DateTimeOffset.UtcNow.ToOffset(AdminNotificationSchedule.SouthAfricaOffset)).ToString("d MMM", CultureInfo.GetCultureInfo("af-ZA"));

    private Task UpdateTitleAsync(string? value) => TitleChanged.InvokeAsync(value ?? "");
    private Task UpdateMessageAsync(string? value) => MessageChanged.InvokeAsync(value ?? "");
    private Task OnTimingChangedAsync() => TimingChanged.InvokeAsync();
    private string T(string af, string en) => LanguageCode == "en" ? en : af;
}
