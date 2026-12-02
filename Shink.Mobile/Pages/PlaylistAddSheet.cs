using Microsoft.Maui.Controls.Shapes;
using Shink.Mobile.Models;
using Shink.Mobile.Services;
using Shink.Shared;
using static Shink.Mobile.Pages.MyStoriesPage;

namespace Shink.Mobile.Pages;

internal sealed class PlaylistAddButton : Button
{
    private MobileStorySummary? _story;

    internal PlaylistAddButton(ContentPage host, MobileApiClient api, SessionState session, MobileStorySummary? story = null)
    {
        Text = "\uf067";
        FontFamily = MobileFavoriteHeart.ResolveFontFamily(true);
        FontSize = 18;
        TextColor = MobileFavoriteHeart.ResolveColor(false);
        BackgroundColor = Colors.Transparent;
        BorderWidth = 0;
        if (DeviceInfo.Platform == DevicePlatform.iOS)
            Shadow = new Shadow { Brush = Brush.Black, Offset = new Point(0, 2), Radius = 7, Opacity = .95f };
        Padding = 0;
        WidthRequest = HeightRequest = 44;
        Margin = new Thickness(0, 0, 6, 6);
        HorizontalOptions = VerticalOptions = LayoutOptions.End;
        ZIndex = 20;
        Bind(story);
        Clicked += async (_, _) =>
        {
            if (_story is not { } selected || host.Navigation.ModalStack.Count > 0 || !IsEnabled) return;
            IsEnabled = false;
            try
            {
                var sheet = new PlaylistAddSheet(api, selected, session.Current.IsSignedIn);
                if (host is LuisterPage luister) await luister.OpenPlaylistPickerAsync(sheet);
                else await host.Navigation.PushModalAsync(sheet, animated: false);
            }
            finally { IsEnabled = true; }
        };
    }

    internal void Bind(MobileStorySummary? story)
    {
        _story = story;
        IsVisible = story is not null && !string.Equals(story.StoryType, "video", StringComparison.OrdinalIgnoreCase);
        SemanticProperties.SetDescription(this, $"Voeg {story?.Title} by ’n speellys");
    }
}

internal sealed class PlaylistAddSheet : ContentPage
{
    // Header, create action and three playlist rows at the default text size.
    private const double PickerHeight = 386;
    private readonly MobileApiClient _api;
    private readonly MobileStorySummary _story;
    private readonly Label _heading = Copy("Voeg by ’n speellys", 22, bold: true);
    private readonly VerticalStackLayout _body = new() { Spacing = 10 };
    private readonly Button _close;
    private readonly Border _sheet;
    private readonly BoxView _backdrop = new() { Color = Color.FromArgb("#99122729"), Opacity = 0 };
    private readonly bool _signedIn;
    private readonly CancellationTokenSource _lifetime = new();
    private MobilePersonalPlaylist[] _lists = [];
    private string? _confirmation;
    private bool _started, _saving, _closing;
#if ANDROID
    private Android.Views.SoftInput? _previousKeyboardMode;
#endif

    internal PlaylistAddSheet(MobileApiClient api, MobileStorySummary story, bool signedIn)
    {
        _api = api;
        _signedIn = signedIn;
        _story = story;
        BackgroundColor = Colors.Transparent;
        SafeAreaEdges = SafeAreaEdges.None;
#if IOS
        Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page.SetModalPresentationStyle(
            On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>(),
            Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.UIModalPresentationStyle.OverFullScreen);
#endif
        var thumbnail = new ProgressiveCachedImage(api, PageHelpers.BuildStoryCardImageRequest(story, api))
            { Aspect = Aspect.AspectFill };
        var header = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
        header.Add(new Border { Content = thumbnail, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 9 },
            WidthRequest = 52, HeightRequest = 66 });
        header.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center,
            Children = { _heading, Copy(story.Title, 15) } }, 1);
        _close = new Button
        {
            Text = "×", FontSize = 26, FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#BD3039"), BackgroundColor = Colors.Transparent,
            WidthRequest = 44, HeightRequest = 44, Padding = 0, BorderWidth = 0,
            VerticalOptions = LayoutOptions.Start, HorizontalOptions = LayoutOptions.End
        };
        SemanticProperties.SetDescription(_close, "Sluit");
        _close.Clicked += async (_, _) => await CloseAsync();
        header.Add(_close, 2);
        var grip = new Grid { HeightRequest = 44, BackgroundColor = Colors.Transparent };
        grip.Add(new BoxView { InputTransparent = true, WidthRequest = 38, HeightRequest = 4, CornerRadius = 2,
            Color = Color.FromArgb("#A4B6AF"), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center });
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnGripPanned;
        grip.GestureRecognizers.Add(pan);

        var panel = new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container, SafeAreaRegions.None,
                SafeAreaRegions.Container, SafeAreaRegions.Container),
            Padding = new Thickness(20, 0, 20, 16),
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) }
        };
        panel.Add(grip);
        header.Margin = new Thickness(0, 0, 0, 16);
        panel.Add(header, 0, 1);
        panel.Add(new PlaylistScrollView { Content = _body }, 0, 2);
        _sheet = new Border
        {
            VerticalOptions = LayoutOptions.End, BackgroundColor = Colors.White, Opacity = 0,
            HeightRequest = signedIn ? PickerHeight : -1,
            StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(24, 24, 0, 0) },
            Content = panel
        };
        _sheet.SizeChanged += OnSheetLaidOut;
        var dismiss = new TapGestureRecognizer();
        dismiss.Tapped += async (_, _) => await CloseAsync();
        SemanticProperties.SetDescription(_backdrop, "Sluit speellyskeuse");
        _backdrop.GestureRecognizers.Add(dismiss);
        var overlay = new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.None,
                SafeAreaRegions.None, SafeAreaRegions.SoftInput),
            Children = { _backdrop, _sheet }
        };
        // The backdrop occupies the available space above the keyboard on both platforms.
        _backdrop.SizeChanged += (_, _) =>
        {
            if (_backdrop.Height <= 0) return;
            var available = _backdrop.Height * .88;
            _sheet.MaximumHeightRequest = available;
            if (_signedIn) _sheet.HeightRequest = Math.Min(PickerHeight, available);
        };
#if IOS
        // Continue the sheet's surface behind the translucent iPhone keyboard.
        var keyboardBackground = new BoxView { Color = _sheet.BackgroundColor, InputTransparent = true,
            VerticalOptions = LayoutOptions.End, HeightRequest = 0 };
        void UpdateKeyboardBackground(object? sender, EventArgs args)
        {
            if (_backdrop.Height >= 0)
                keyboardBackground.HeightRequest = Math.Max(0, overlay.Height - _backdrop.Bounds.Bottom);
        }
        overlay.SizeChanged += UpdateKeyboardBackground;
        _backdrop.SizeChanged += UpdateKeyboardBackground;
        Content = new Grid { SafeAreaEdges = SafeAreaEdges.None, Children = { keyboardBackground, overlay } };
#else
        Content = overlay;
#endif
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        // Resize this sheet above the keyboard so its save action stays reachable.
        if (Platform.CurrentActivity?.Window is { } window && window.Attributes is { } attributes)
        {
            _previousKeyboardMode = attributes.SoftInputMode;
            window.SetSoftInputMode((attributes.SoftInputMode & ~Android.Views.SoftInput.MaskAdjust)
                | Android.Views.SoftInput.AdjustResize);
        }
#endif
        if (_started) return;
        _started = true;
        if (_signedIn)
        {
            await LoadAsync();
            return;
        }

        _body.Add(Copy("Teken in om hierdie storie by jou eie speellys te voeg."));
        _body.Add(ActionButton("Teken in", async () =>
        {
            if (await CloseAsync())
                await Shell.Current.GoToAsync(nameof(AccountPage), new ShellNavigationQueryParameters { ["signIn"] = true, ["returnUrl"] = "/luister" });
        }));
    }

    // Android's ScrollView can request the full viewport even for a single playlist.
    private sealed class PlaylistScrollView : ScrollView
    {
        protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
        {
            var contentHeight = Content.Measure(widthConstraint, double.PositiveInfinity).Height;
            return base.MeasureOverride(widthConstraint, Math.Min(heightConstraint, contentHeight));
        }
    }

    private async void OnSheetLaidOut(object? sender, EventArgs args)
    {
        if (_sheet.Height <= 0 || _closing) return;
        _sheet.SizeChanged -= OnSheetLaidOut;
        if (CharacterAnimations.ReduceMotion)
        {
            _sheet.Opacity = _backdrop.Opacity = 1;
            return;
        }

        _sheet.TranslationY = _sheet.Height;
        _sheet.Opacity = 1;
        await Task.WhenAll(_sheet.TranslateToAsync(0, 0, 270, Easing.CubicOut),
            _backdrop.FadeToAsync(1, 200, Easing.CubicOut));
    }

    private async void OnGripPanned(object? sender, PanUpdatedEventArgs e)
    {
        if (_closing || _saving) return;
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _sheet.CancelAnimations();
                _backdrop.CancelAnimations();
                break;
            case GestureStatus.Running:
                _sheet.TranslationY = Math.Clamp(e.TotalY, 0, _sheet.Height);
                _backdrop.Opacity = 1 - _sheet.TranslationY / Math.Max(1, _sheet.Height);
                break;
            case GestureStatus.Completed when _sheet.TranslationY > Math.Min(72, _sheet.Height * .25):
                await CloseAsync();
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                if (CharacterAnimations.ReduceMotion)
                {
                    _sheet.TranslationY = 0;
                    _backdrop.Opacity = 1;
                }
                else
                {
                    await Task.WhenAll(_sheet.TranslateToAsync(0, 0, 170, Easing.CubicOut),
                        _backdrop.FadeToAsync(1, 170));
                }
                break;
        }
    }

    private async Task<bool> CloseAsync()
    {
        if (_saving || _closing || Navigation.ModalStack.LastOrDefault() != this) return false;
        _closing = true;
        _sheet.InputTransparent = true;
        _sheet.CancelAnimations();
        _backdrop.CancelAnimations();
        if (!CharacterAnimations.ReduceMotion && _sheet.Height > 0)
            await Task.WhenAll(_sheet.TranslateToAsync(0, _sheet.Height, 200, Easing.CubicIn),
                _backdrop.FadeToAsync(0, 200));
        await Navigation.PopModalAsync(animated: false);
        return true;
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync();
        return true;
    }

    protected override void OnDisappearing()
    {
        _lifetime.Cancel();
#if ANDROID
        if (_previousKeyboardMode is { } mode) Platform.CurrentActivity?.Window?.SetSoftInputMode(mode);
#endif
        base.OnDisappearing();
    }

    private async Task LoadAsync()
    {
        _body.Clear();
        _body.Add(Copy("Jou speellyste laai…"));
        try
        {
            var lists = await _api.GetPersonalPlaylistsAsync(_lifetime.Token) ?? throw new InvalidDataException();
            if (_lifetime.IsCancellationRequested) return;
            _lists = lists;
            _confirmation = null;
            if (lists.Length == 0) ShowCreateForm();
            else ShowPlaylists();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { if (!_lifetime.IsCancellationRequested) ShowError("Ons kon nie jou speellyste laai nie. Probeer asseblief weer."); }
    }

    private void ShowCreateForm(bool focusName = false)
    {
        _body.Clear();
        _heading.Text = "Skep ’n speellys";
        var label = _lists.Length == 0 ? "Naam van jou eerste speellys" : "Naam van jou nuwe speellys";
        var entry = new Entry { MaxLength = 80, Placeholder = "bv. Slaaptydstories", TextColor = Color.FromArgb("#243238"), ReturnType = ReturnType.Done };
#if IOS
        // The keyboard already has a Done key. Its extra transparent toolbar exposes the cover.
        entry.HandlerChanged += (_, _) =>
        {
            if (entry.Handler?.PlatformView is UIKit.UITextField field)
                field.InputAccessoryView = null;
        };
#endif
        var create = ActionButton("Skep en voeg by", () => SaveAsync(null, entry.Text));
        create.IsEnabled = false;
        entry.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(entry.Text);
        entry.Completed += async (_, _) => await SaveAsync(null, entry.Text);
        _body.Add(Copy(label, 15, bold: true));
        SemanticProperties.SetDescription(entry, label);
        _body.Add(entry);
        _body.Add(create);
        if (_lists.Length > 0)
            _body.Add(SecondaryButton("Terug", ShowPlaylists));
        if (focusName) entry.Dispatcher.Dispatch(() => entry.Focus());
    }

    private void ShowPlaylists()
    {
        _body.Clear();
        _heading.Text = _confirmation is null ? "Kies ’n speellys" : "Jou speellys";
        if (_confirmation is not null) _body.Add(Copy(_confirmation, 17));

        if (_lists.Length < PersonalPlaylistLimits.MaximumPerAccount)
            _body.Add(SecondaryButton("Skep ’n nuwe speellys", () => ShowCreateForm(focusName: true)));
        else
            _body.Add(Copy(PersonalPlaylistLimits.LimitMessage, 15));
        if (_confirmation is not null) return;

        foreach (var list in _lists)
        {
            var contains = list.StorySlugs.Contains(_story.Slug, StringComparer.OrdinalIgnoreCase);
            var full = list.StorySlugs.Count >= 100;
            var detail = contains ? "Reeds bygevoeg" : full ? "Speellys is vol"
                : list.StorySlugs.Count == 1 ? "1 storie" : $"{list.StorySlugs.Count} stories";
            var row = new Grid
            {
                MinimumHeightRequest = 56, ColumnSpacing = 12,
                ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }
            };
            var icon = new Label { Text = "\uf03a", FontFamily = MobileFavoriteHeart.ResolveFontFamily(true),
                TextColor = Color.FromArgb("#376B60"), FontSize = 18,
                HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
            row.Add(new Border { WidthRequest = 44, HeightRequest = 44, VerticalOptions = LayoutOptions.Center,
                StrokeThickness = 0, BackgroundColor = Color.FromArgb("#E8F1EE"),
                StrokeShape = new RoundRectangle { CornerRadius = 10 }, Content = icon });
            var caption = Copy(detail, 13);
            caption.TextColor = Color.FromArgb("#526963");
            row.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = 2,
                Children = { Copy(list.Title, 17, bold: true), caption } }, 1);
            var mark = Copy(contains ? "✓" : full ? "" : "+", 24);
            mark.VerticalTextAlignment = TextAlignment.Center;
            row.Add(mark, 2);
            var choose = new Button { BackgroundColor = Colors.Transparent, BorderWidth = 0, IsEnabled = !contains && !full };
            SemanticProperties.SetDescription(choose, $"{list.Title}, {detail}");
            choose.Clicked += async (_, _) => await SaveAsync(list, null);
            row.Add(choose);
            Grid.SetColumnSpan(choose, 3);
            _body.Add(row);
        }
    }

    private static Button SecondaryButton(string text, Action action)
    {
        var button = new Button { Text = text, TextColor = Color.FromArgb("#164940"), BackgroundColor = Color.FromArgb("#E8F1EE"),
            CornerRadius = 14, MinimumHeightRequest = 44 };
        button.Clicked += (_, _) => action();
        return button;
    }

    private async Task SaveAsync(MobilePersonalPlaylist? list, string? name)
    {
        if (_closing || _saving || _lifetime.IsCancellationRequested || (list is null && string.IsNullOrWhiteSpace(name))) return;
        _saving = true;
        _close.IsEnabled = false;
        _body.Clear();
        _body.Add(Copy("Storie word bygevoeg…"));
        try
        {
            if (list is null)
            {
                var saved = await _api.SavePersonalPlaylistAsync(null, name!.Trim(), [_story.Slug], _lifetime.Token) ?? throw new InvalidDataException();
                _lists = [.. _lists, saved];
                _confirmation = $"By “{saved.Title}” gevoeg.";
            }
            else
            {
                var saved = await _api.AppendPlaylistStoryAsync(list.PlaylistId, _story.Slug, _lifetime.Token) ?? throw new InvalidDataException();
                _confirmation = saved.AlreadyAdded ? $"Reeds in “{saved.Title}”." : $"By “{saved.Title}” gevoeg.";
            }
            ShowPlaylists();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException ex) { ShowError(ex.Message); }
        catch (Exception) { ShowError("Ons kon nie die storie byvoeg nie. Gaan jou verbinding na en probeer weer."); }
        finally { _saving = false; _close.IsEnabled = true; }
    }

    private void ShowError(string message)
    {
        _body.Clear();
        _body.Add(Copy(message));
        _body.Add(ActionButton("Probeer weer", LoadAsync));
    }
}
