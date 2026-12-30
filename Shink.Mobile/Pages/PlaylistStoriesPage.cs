using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Shink.Mobile.Models;
using Shink.Mobile.Services;

namespace Shink.Mobile.Pages;

public sealed class PlaylistStoriesPage : ContentPage, IQueryAttributable
{
    private const string BackIconGlyph = "\uf060";
    private const string PlaylistPlayIconGlyph = "\uf144";
    private const string DownIconGlyph = "\uf107";
    private const string LockIconGlyph = "\uf023";
    private const string HeartIconGlyph = "\uf004";
    private const double StoryCardMaximumWidth = 174;
    private const double StoryCardHorizontalMargin = 7;
    private const double StoryGridHorizontalSpacing = 12;
    private const double BackButtonOverlayHeight = 96;
    private static bool IsAndroid => DeviceInfo.Current.Platform == DevicePlatform.Android;
    private static readonly Color DefaultPageColor = Color.FromArgb("#FFFFFF");
    private static readonly Color DefaultTextColor = Color.FromArgb("#33424B");
    private static readonly Color AccentColor = Color.FromArgb("#F5AA4F");
    private static readonly IReadOnlyDictionary<string, LegacyShowcaseAppearance> LegacyShowcaseAppearances =
        new Dictionary<string, LegacyShowcaseAppearance>(StringComparer.OrdinalIgnoreCase)
        {
            ["storie-hoekie"] = new(
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fstorie-hoekie-cover-20260422132833-8013b513811541a19f4465ae2af39198.png",
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fstorie-hoekie-thumbnail-20260422132701-aaa3275fa3a6477abad10838e9a37294.png",
                "#F5F9DC", "#F5F9DC", "#33424B"),
            ["bybelstories"] = new(
                "https://www.schink.co.za/branding/uploaded/playlists/2026/04/bybelstories-backdrop-20260405121904-fc3c2a39dc884cf4a9e039a1f4acc9ac.png",
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fbybelstories-thumbnail-20260415125842-de99946c1c264054a4b6640b995cb1e0.png",
                "#FFFFFF", "#FFFFFF", "#33424B"),
            ["woordjieland"] = new(
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fdankie-en-die-mislukke-skree-cover-20260415150055-c503ad918d3d434aa7d1322b42fa1a7b.jpg",
                null,
                "#FFFFFF", "#FFFFFF", "#33424B"),
            ["vrugte-eiland"] = new(
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F03%2Fsuurlemoentjie-cover-20260331120905-b2800d79a79f4653ba68703964dd007c.jpg",
                null,
                "#FFFFFF", "#FFFFFF", "#33424B"),
            ["die-alledaagse-held"] = new(
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fdie-alledaagse-held-cover-20260422145207-23d7c3d29ebf4160b3eae82d224cee9b.png",
                "https://www.schink.co.za/media/image?src=https%3A%2F%2Fmedia.prioritybit.co.za%2Fuploaded%2Fstories%2Fimages%2F2026%2F04%2Fdie-alledaagse-held-thumbnail-20260422145205-9037a0a2436248e2805ab85e57e04ac6.png",
                "#FFFFFF", "#FFFFFF", "#33424B")
        };

    private readonly MobileApiClient _apiClient;
    private readonly MobileAnalyticsService _analytics;
    private readonly SessionState _sessionState;
    private readonly PlaylistPlaybackState _playlistPlaybackState;
    private readonly PlayerTransitionBackdropState _transitionBackdropState;
    private readonly ObservableCollection<StoryCardItem> _stories = [];
    private readonly GridItemsLayout _storiesLayout;
    private readonly CollectionView _storiesView;
    private MobilePlaylist? _playlist;
    private readonly MobileStoryAccessRefresh _accessRefresh = new();
    private CancellationTokenSource? _accessRefreshCancellation;
    private Border? _hero;
    private Color _pageTextColor = DefaultTextColor;
    private double _lastPageWidth;
    private double _lastPageHeight;

    public double StoryCardWidth { get; private set; } = StoryCardMaximumWidth;
    public double StoryCoverHeight => StoryCardWidth * 4d / 3d;

    public PlaylistStoriesPage(
        MobileApiClient apiClient,
        SessionState sessionState,
        PlaylistPlaybackState playlistPlaybackState,
        StoryPlaybackSession storyPlaybackSession,
        PlayerTransitionBackdropState transitionBackdropState,
        MobileAnalyticsService analytics)
    {
        _apiClient = apiClient;
        _analytics = analytics;
        _sessionState = sessionState;
        _playlistPlaybackState = playlistPlaybackState;
        _transitionBackdropState = transitionBackdropState;

        Title = "Speellys stories";
        SafeAreaEdges = SafeAreaEdges.None;
        BackgroundColor = DefaultPageColor;
        Shell.SetNavBarIsVisible(this, false);
        Shell.SetTabBarIsVisible(this, false);

        _storiesLayout = new GridItemsLayout(2, ItemsLayoutOrientation.Vertical)
        {
            HorizontalItemSpacing = StoryGridHorizontalSpacing,
            VerticalItemSpacing = 16
        };

        _storiesView = new CollectionView
        {
            AutomationId = "playlist-stories",
            BackgroundColor = Colors.Transparent,
            ItemsSource = _stories,
            SelectionMode = SelectionMode.None,
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem,
            ItemsLayout = _storiesLayout,
            ItemTemplate = new DataTemplate(BuildStoryCard),
            Margin = 0,
            Footer = new BoxView { HeightRequest = 26, Color = Colors.Transparent },
            EmptyView = new Label
            {
                Text = "Geen stories is tans beskikbaar nie.",
                TextColor = DefaultTextColor,
                FontSize = 16,
                Margin = new Thickness(20),
                HorizontalTextAlignment = TextAlignment.Center
            }
        };
#if IOS
        _storiesView.Loaded += OnStoriesViewFirstLoaded;
#endif

        var pageContent = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Children =
            {
                _storiesView,
                BuildFixedBackButtonOverlay("Gaan terug na Luister")
            }
        };
        Content = PersistentPlaybackHost.Wrap(pageContent, storyPlaybackSession);
    }

#if IOS
    private UIKit.UICollectionView? NativeStoriesCollection =>
        (_storiesView.Handler?.PlatformView as UIKit.UIView)?.NextResponder is UIKit.UICollectionViewController controller
            ? controller.CollectionView
            : null;

    private void OnStoriesViewFirstLoaded(object? sender, EventArgs e)
    {
        _storiesView.Loaded -= OnStoriesViewFirstLoaded;
        _storiesView.Dispatcher.Dispatch(() =>
        {
            // MAUI puts the showcase header in the top inset, above story index zero.
            if (NativeStoriesCollection is { } collection)
            {
                collection.LayoutIfNeeded();
                collection.SetContentOffset(
                    new CoreGraphics.CGPoint(collection.ContentOffset.X, -collection.AdjustedContentInset.Top),
                    animated: false);
            }
        });
    }
#endif

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("playlist", out var value) && value is MobilePlaylist playlist)
        {
            SetPlaylist(playlist);
            _accessRefresh.MarkRefreshed(_sessionState.Current);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _accessRefreshCancellation = new CancellationTokenSource();
        _sessionState.Changed += OnAccessSessionChanged;
        _ = RefreshStoryAccessAsync();
        if (_playlist is not null)
            _analytics.TrackEvent("mobile_playlist_viewed", new Dictionary<string, object>
            {
                ["playlist_slug"] = _playlist.Slug,
                ["story_count"] = _playlist.Stories.Count
            });
    }

    protected override void OnDisappearing()
    {
        _sessionState.Changed -= OnAccessSessionChanged;
        _accessRefreshCancellation?.Cancel();
        _accessRefreshCancellation?.Dispose();
        _accessRefreshCancellation = null;
        base.OnDisappearing();
    }

    private void OnAccessSessionChanged(MobileSession session) =>
        MainThread.BeginInvokeOnMainThread(() => _ = RefreshStoryAccessAsync());

    private async Task RefreshStoryAccessAsync()
    {
        if (_playlist is null || _accessRefreshCancellation is null) return;
        try
        {
            await _accessRefresh.RefreshAsync(
                () => _sessionState.Current,
                token => _apiClient.GetLuisterAsync(token),
                response =>
                {
                    if (MobileStoryAccessRefresh.FindPlaylist(response, _playlist.Slug) is { } playlist)
                        SetPlaylist(playlist);
                },
                _accessRefreshCancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _analytics.TrackRecoverableFailure(ex, "mobile_playlist_access_refresh"); }
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);

        if (width > 0 && Math.Abs(width - _lastPageWidth) >= 1)
        {
            _lastPageWidth = width;
            var span = GetStoryGridSpan(width);
            var columnWidth = (width - (span - 1) * StoryGridHorizontalSpacing) / span;
            StoryCardWidth = Math.Clamp(columnWidth - 2 * StoryCardHorizontalMargin, 1, StoryCardMaximumWidth);
            OnPropertyChanged(nameof(StoryCardWidth));
            OnPropertyChanged(nameof(StoryCoverHeight));
            _storiesLayout.Span = span;
        }

        if (_hero is null || height <= 0 || Math.Abs(height - _lastPageHeight) < 1)
        {
            return;
        }

        _lastPageHeight = height;
        _hero.HeightRequest = Math.Clamp(height * 0.8, 480, 720);
    }

    private static int GetStoryGridSpan(double width) =>
        Math.Clamp((int)Math.Floor(
            (width + StoryGridHorizontalSpacing) /
            (StoryCardMaximumWidth + StoryCardHorizontalMargin * 2 + StoryGridHorizontalSpacing)),
            2,
            6);

    private void SetPlaylist(MobilePlaylist playlist)
    {
        _playlist = playlist;
        var appearance = ResolveShowcaseAppearance(playlist);
        _pageTextColor = appearance.FontColor;
        BackgroundColor = appearance.BackgroundEndColor;
        _stories.Clear();
        foreach (var story in playlist.Stories)
        {
            _stories.Add(new StoryCardItem(
                story,
                IsAndroid
                    ? PageHelpers.BuildStoryCardImageRequest(story, _apiClient, "schink_background.jpeg")
                    : PageHelpers.BuildStoryImageRequest(story, _apiClient, "schink_background.jpeg")));
        }

        _storiesView.Header = BuildHeader(playlist, appearance);
    }

    private View BuildHeader(MobilePlaylist playlist, ShowcaseAppearance appearance)
    {
        // Scroll the gradient with the artwork so the colours meet at every scroll position.
        Brush introBackground = appearance.BackgroundStartColor.Equals(appearance.BackgroundEndColor)
            ? new SolidColorBrush(appearance.BackgroundStartColor)
            : new LinearGradientBrush(
                [
                    new GradientStop(appearance.BackgroundStartColor, 0),
                    new GradientStop(appearance.BackgroundEndColor, 1)
                ],
                new Point(0, 0),
                new Point(0, 1));
        var body = new VerticalStackLayout
        {
            Spacing = 16,
            Padding = new Thickness(0, 16, 0, 0),
            Background = introBackground,
            Children = { BuildIntro(playlist) }
        };

        if (playlist.ShowcaseStory is { } showcaseStory)
        {
            body.Children.Add(BuildFeaturedStory(showcaseStory));
        }

        body.Children.Add(new Label
        {
            Text = "Stories in hierdie speellys",
            TextColor = _pageTextColor,
            FontFamily = "PoppinsSemiBold",
            FontSize = 22,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(14, 2, 14, 0)
        });
        return new VerticalStackLayout
        {
            Spacing = 0,
            Children = { BuildHero(playlist, appearance), body }
        };
    }

    private View BuildHero(MobilePlaylist playlist, ShowcaseAppearance appearance)
    {
        var backdrop = new ProgressiveCachedImage(
            _apiClient,
            new ProgressiveImageRequest(appearance.BackdropUrl, FallbackFile: "schink_background.jpeg"))
        {
            Aspect = Aspect.AspectFill
        };

        var start = appearance.BackgroundStartColor;
        var artworkFade = new Grid
        {
            InputTransparent = true,
            Background = new LinearGradientBrush(
                [
                    new GradientStop(start.WithAlpha(0), 0.70f),
                    new GradientStop(start.WithAlpha(0.07f), 0.75f),
                    new GradientStop(start.WithAlpha(0.50f), 0.85f),
                    new GradientStop(start.WithAlpha(0.93f), 0.95f),
                    new GradientStop(start, 1)
                ],
                new Point(0, 0),
                new Point(0, 1))
        };
        var heroGrid = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            BackgroundColor = appearance.BackgroundStartColor,
            Children = { backdrop, artworkFade }
        };

        if (!string.IsNullOrWhiteSpace(appearance.LogoUrl))
        {
            var logo = new ProgressiveCachedImage(
                _apiClient,
                new ProgressiveImageRequest(appearance.LogoUrl))
            {
                Aspect = Aspect.AspectFit,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                WidthRequest = 0,
                HeightRequest = 360,
                Margin = new Thickness(0, 34, 0, 82),
                Shadow = IsAndroid
                    ? null!
                    : new Shadow
                    {
                        Brush = Brush.Black,
                        Offset = new Point(0, 14),
                        Radius = 28,
                        Opacity = 0.36f
                    }
            };
            // Reserve 24 units on each side and center the resulting image in the full hero.
            heroGrid.SizeChanged += (_, _) => logo.WidthRequest = Math.Clamp(heroGrid.Width - 48, 0, 346);
            heroGrid.Children.Add(logo);
        }

        var actions = new Border
        {
            BackgroundColor = Color.FromArgb("#EBFFFFFF"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 28 },
            Padding = 5,
            Margin = new Thickness(12, 0, 12, 14),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Content = new HorizontalStackLayout
            {
                Spacing = 5,
                Children =
                {
                    BuildActionPill(
                        PlaylistPlayIconGlyph,
                        "Speel Speellys",
                        AccentColor,
                        OpenPlaylistPlayerAsync),
                    BuildActionPill(
                        DownIconGlyph,
                        "Kies 'n Storie",
                        Color.FromArgb("#F4F6F8"),
                        ScrollToStoriesAsync,
                        stroke: Color.FromArgb("#24202B35"))
                }
            }
        };
        heroGrid.Children.Add(actions);

        _hero = new Border
        {
            HeightRequest = 620,
            BackgroundColor = appearance.BackgroundStartColor,
            StrokeThickness = 0,
            Content = heroGrid
        };
        return _hero;
    }

    private View BuildIntro(MobilePlaylist playlist)
    {
        var stack = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(18, 0),
            HorizontalOptions = LayoutOptions.Center,
            MaximumWidthRequest = 900
        };

        if (!string.IsNullOrWhiteSpace(playlist.Description))
        {
            stack.Children.Add(new Label
            {
                Text = playlist.Description,
                TextColor = _pageTextColor,
                FontSize = 15,
                LineHeight = 1.42,
                HorizontalTextAlignment = TextAlignment.Center
            });
        }

        stack.Children.Add(new Label
        {
            Text = playlist.Stories.Count == 1
                ? "1 STORIE OM TE LUISTER"
                : $"{playlist.Stories.Count} STORIES OM TE LUISTER",
            TextColor = _pageTextColor,
            FontFamily = "PoppinsBold",
            FontSize = 13,
            CharacterSpacing = 0.5,
            HorizontalTextAlignment = TextAlignment.Center
        });
        return stack;
    }

    private View BuildFeaturedStory(MobileStorySummary story)
    {
        var image = new ProgressiveCachedImage(
            _apiClient,
            PageHelpers.BuildStoryImageRequest(story, _apiClient, "schink_background.jpeg"))
        {
            Aspect = Aspect.AspectFill
        };
        var imageGrid = new Grid { Children = { image } };
        if (story.IsLocked)
        {
            imageGrid.Children.Add(BuildLockBadge());
        }
        imageGrid.Children.Add(BuildFavoriteButton(story, topMargin: 8, rightMargin: 8));
        imageGrid.Children.Add(new PlaylistAddButton(this, _apiClient, _sessionState, story));

        var cover = new Border
        {
            BackgroundColor = Color.FromArgb("#0F1116"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            HeightRequest = IsMusicStory(story) ? 350 : 220,
            Content = imageGrid,
            Shadow = IsAndroid
                ? null!
                : new Shadow
                {
                    Brush = Brush.Black,
                    Offset = new Point(0, 16),
                    Radius = 28,
                    Opacity = 0.22f
                }
        };
        cover.SizeChanged += (_, _) => cover.HeightRequest = IsMusicStory(story)
            ? cover.Width
            : cover.Width * 9d / 16d;

        var card = new VerticalStackLayout
        {
            Spacing = 9,
            Margin = new Thickness(16, 0),
            MaximumWidthRequest = 680,
            HorizontalOptions = LayoutOptions.Center,
            Children =
            {
                cover,
                new Label
                {
                    Text = story.Title,
                    TextColor = _pageTextColor,
                    FontFamily = "PoppinsSemiBold",
                    FontSize = 21,
                    HorizontalTextAlignment = TextAlignment.Center
                },
                new Label
                {
                    Text = story.Description,
                    TextColor = _pageTextColor,
                    FontSize = 14,
                    LineHeight = 1.42,
                    HorizontalTextAlignment = TextAlignment.Center
                }
            }
        };
        image.GestureRecognizers.Add(BuildStoryTap(story));
        SemanticProperties.SetDescription(image, $"Luister na {story.Title}");
        foreach (var caption in card.Children.OfType<Label>())
            caption.GestureRecognizers.Add(BuildStoryTap(story));
        return card;
    }

    private View BuildStoryCard()
    {
        var image = new ProgressiveCachedImage(_apiClient) { Aspect = Aspect.AspectFill };
        image.SetBinding(ProgressiveCachedImage.RequestProperty, nameof(StoryCardItem.ImageRequest));

        var favorite = new Button
        {
            Text = HeartIconGlyph,
            FontFamily = "FontAwesomeSolid",
            FontSize = 17,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 38,
            HeightRequest = 38,
            Padding = 0,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 5, 5, 0)
        };
        favorite.SetBinding(Button.TextColorProperty, nameof(StoryCardItem.FavoriteColor));
        favorite.Clicked += async (sender, _) =>
        {
            if ((sender as BindableObject)?.BindingContext is StoryCardItem item)
            {
                await ToggleFavoriteAsync(item.Story);
            }
        };

        var add = new PlaylistAddButton(this, _apiClient, _sessionState);
        add.BindingContextChanged += (_, _) => add.Bind((add.BindingContext as StoryCardItem)?.Story);
        var coverGrid = new Grid { Children = { image, favorite, add } };
        var cover = new Border
        {
            BackgroundColor = Color.FromArgb("#0F1116"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            Content = coverGrid,
            Shadow = IsAndroid
                ? null!
                : new Shadow
                {
                    Brush = Brush.Black,
                    Offset = new Point(0, 9),
                    Radius = 18,
                    Opacity = 0.23f
                }
        };
        cover.SetBinding(HeightRequestProperty, static (PlaylistStoriesPage page) => page.StoryCoverHeight, source: this);

        var title = new Label
        {
            TextColor = _pageTextColor,
            FontFamily = "Poppins",
            FontSize = 15,
            LineHeight = 1.3,
            MaxLines = 1,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        title.SetBinding(Label.TextProperty, nameof(StoryCardItem.Title));

        var card = new VerticalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(StoryCardHorizontalMargin, 0),
            HorizontalOptions = LayoutOptions.Center,
            Children = { cover, title }
        };
        card.SetBinding(WidthRequestProperty, static (PlaylistStoriesPage page) => page.StoryCardWidth, source: this);
        image.GestureRecognizers.Add(BuildStoryTap());
        title.GestureRecognizers.Add(BuildStoryTap());
        return card;
    }

    private TapGestureRecognizer BuildStoryTap(MobileStorySummary? featuredStory = null)
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (sender, _) =>
        {
            var story = featuredStory ?? ((sender as View)?.BindingContext as StoryCardItem)?.Story;
            if (story is not null) await OpenStoryAsync(story);
        };
        return tap;
    }

    private static Border BuildLockBadge() =>
        new()
        {
            InputTransparent = true,
            BackgroundColor = AccentColor,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 32 },
            WidthRequest = 64,
            HeightRequest = 64,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label
            {
                Text = LockIconGlyph,
                FontFamily = "FontAwesomeSolid",
                FontSize = 18,
                TextColor = Color.FromArgb("#1A1A1A"),
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            }
        };

    private Button BuildFavoriteButton(MobileStorySummary story, double topMargin, double rightMargin)
    {
        var button = new Button
        {
            Text = HeartIconGlyph,
            FontFamily = "FontAwesomeSolid",
            FontSize = 18,
            TextColor = story.IsFavorite ? Color.FromArgb("#FFE6EF") : Colors.White,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, topMargin, rightMargin, 0)
        };
        SemanticProperties.SetDescription(button, story.IsFavorite ? "Verwyder uit gunstelinge" : "Voeg by gunstelinge");
        button.Clicked += async (_, _) => await ToggleFavoriteAsync(story);
        return button;
    }

    private static Border BuildActionPill(
        string glyph,
        string text,
        Color background,
        Func<Task> action,
        Color? stroke = null)
    {
        var content = new HorizontalStackLayout
        {
            Spacing = 7,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = glyph,
                    FontFamily = "FontAwesomeSolid",
                    FontSize = 14,
                    TextColor = Color.FromArgb("#151515"),
                    VerticalTextAlignment = TextAlignment.Center
                },
                new Label
                {
                    Text = text,
                    FontFamily = "PoppinsSemiBold",
                    FontSize = 13,
                    TextColor = Color.FromArgb("#151515"),
                    VerticalTextAlignment = TextAlignment.Center,
                    LineBreakMode = LineBreakMode.NoWrap
                }
            }
        };
        var pill = new Border
        {
            BackgroundColor = background,
            Stroke = stroke ?? Colors.Transparent,
            StrokeThickness = stroke is null ? 0 : 1,
            StrokeShape = new RoundRectangle { CornerRadius = 23 },
            HeightRequest = 46,
            Padding = new Thickness(12, 0),
            Content = content
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await action();
        pill.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(pill, text);
        return pill;
    }

    private async Task OpenPlaylistPlayerAsync()
    {
        if (_playlist is null)
        {
            return;
        }

        var firstStory = _playlist.Stories.FirstOrDefault(story => !story.IsLocked)
            ?? _playlist.Stories.FirstOrDefault();
        _playlistPlaybackState.Set(_playlist, firstStory);
        await Shell.Current.GoToAsync(
            nameof(PlaylistDetailPage),
            animate: false,
            parameters: new Dictionary<string, object> { ["playlist"] = _playlist });
    }

    private Task ScrollToStoriesAsync()
    {
        if (_stories.Count == 0)
            return Task.CompletedTask;

#if IOS
        if (NativeStoriesCollection is { } collection)
        {
            collection.LayoutIfNeeded();
            // The grid starts at content offset zero. Leave the first row below the back button.
            var inset = collection.AdjustedContentInset;
            var bottom = collection.ContentSize.Height - collection.Bounds.Height + inset.Bottom;
            var target = Math.Max(-inset.Top, Math.Min(-BackButtonOverlayHeight, bottom));
            collection.SetContentOffset(new CoreGraphics.CGPoint(collection.ContentOffset.X, target), animated: true);
            return Task.CompletedTask;
        }
#endif
        _storiesView.ScrollTo(0, position: ScrollToPosition.Start, animate: true);
        return Task.CompletedTask;
    }

    private async Task OpenStoryAsync(MobileStorySummary story)
    {
        if (_playlist is null)
        {
            return;
        }

        _analytics.TrackEvent("mobile_playlist_story_selected", new Dictionary<string, object>
        {
            ["playlist_slug"] = _playlist.Slug,
            ["story_slug"] = story.Slug,
            ["source"] = story.Source,
            ["is_locked"] = story.IsLocked
        });

        if (story.IsLocked)
        {
            await PageHelpers.OpenPlansForStoryAsync(story, _sessionState);
            return;
        }

        _playlistPlaybackState.Set(_playlist, story);
        await _transitionBackdropState.CaptureAsync();
        await Shell.Current.GoToAsync(
            $"{nameof(StoryDetailPage)}?slug={Uri.EscapeDataString(story.Slug)}&source={Uri.EscapeDataString(story.Source)}",
            animate: false,
            parameters: new Dictionary<string, object>
            {
                ["preview"] = story,
                ["playbackQueue"] = _playlistPlaybackState
            });
    }

    private async Task ToggleFavoriteAsync(MobileStorySummary story)
    {
        if (!_sessionState.Current.IsSignedIn)
        {
            await DisplayAlertAsync("Teken in", "Teken eers in om gunstelinge te stoor.", "Reg so");
            return;
        }

        try
        {
            var isFavorite = await _apiClient.SetFavoriteAsync(story.Slug, story.Source, !story.IsFavorite);
            foreach (var item in _stories.Where(item => SameStory(item.Story, story)))
            {
                item.SetFavorite(isFavorite);
            }

            if (_playlist is not null)
            {
                _playlist = _playlist with
                {
                    Stories = _playlist.Stories
                        .Select(candidate => SameStory(candidate, story)
                            ? candidate with { IsFavorite = isFavorite }
                            : candidate)
                        .ToArray(),
                    ShowcaseStory = _playlist.ShowcaseStory is { } showcase && SameStory(showcase, story)
                        ? showcase with { IsFavorite = isFavorite }
                        : _playlist.ShowcaseStory
                };
                _storiesView.Header = BuildHeader(_playlist, ResolveShowcaseAppearance(_playlist));
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Kon nie stoor nie", ex.Message, "Reg so");
        }
    }

    private static bool SameStory(MobileStorySummary left, MobileStorySummary right) =>
        string.Equals(left.Slug, right.Slug, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Source, right.Source, StringComparison.OrdinalIgnoreCase);

    private static Grid BuildFixedBackButtonOverlay(string description)
    {
        var backButton = new Button
        {
            Text = BackIconGlyph,
            FontFamily = "FontAwesomeSolid",
            FontSize = 22,
            TextColor = Colors.White,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            WidthRequest = 52,
            HeightRequest = 52,
            Padding = 0,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Shadow = new Shadow
            {
                Brush = Brush.Black,
                Offset = new Point(0, 1),
                Radius = 4,
                Opacity = 0.45f
            }
        };
        SemanticProperties.SetDescription(backButton, description);
        backButton.Clicked += async (_, _) => await Shell.Current.GoToAsync("..", animate: false);

        return new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(
                SafeAreaRegions.None,
                SafeAreaRegions.Container,
                SafeAreaRegions.None,
                SafeAreaRegions.None),
            HeightRequest = BackButtonOverlayHeight,
            Padding = new Thickness(16, 2, 0, 0),
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Start,
            ZIndex = 100,
            Children = { backButton }
        };
    }

    private static ShowcaseAppearance ResolveShowcaseAppearance(MobilePlaylist playlist)
    {
        var hasApiAppearance = !string.IsNullOrWhiteSpace(playlist.LogoUrl) ||
            !string.IsNullOrWhiteSpace(playlist.BackgroundStartColorHex) ||
            !string.IsNullOrWhiteSpace(playlist.BackgroundEndColorHex) ||
            !string.IsNullOrWhiteSpace(playlist.FontColorHex);
        if (hasApiAppearance)
        {
            var startColor = ParseColor(playlist.BackgroundStartColorHex, DefaultPageColor);
            return new ShowcaseAppearance(
                playlist.BackdropUrl,
                playlist.LogoUrl,
                startColor,
                ParseColor(playlist.BackgroundEndColorHex, startColor),
                ParseColor(playlist.FontColorHex, DefaultTextColor));
        }

        if (LegacyShowcaseAppearances.TryGetValue(playlist.Slug, out var legacy))
        {
            return new ShowcaseAppearance(
                legacy.BackdropUrl,
                legacy.LogoUrl,
                ParseColor(legacy.BackgroundStartColorHex, DefaultPageColor),
                ParseColor(legacy.BackgroundEndColorHex, DefaultPageColor),
                ParseColor(legacy.FontColorHex, DefaultTextColor));
        }

        return new ShowcaseAppearance(
            playlist.BackdropUrl,
            null,
            DefaultPageColor,
            DefaultPageColor,
            DefaultTextColor);
    }

    private static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        try
        {
            return Color.FromArgb(value.Trim());
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    private static bool IsMusicStory(MobileStorySummary story) =>
        string.Equals(story.StoryType, "music", StringComparison.OrdinalIgnoreCase);

    private sealed record ShowcaseAppearance(
        string BackdropUrl,
        string? LogoUrl,
        Color BackgroundStartColor,
        Color BackgroundEndColor,
        Color FontColor);

    private sealed record LegacyShowcaseAppearance(
        string BackdropUrl,
        string? LogoUrl,
        string BackgroundStartColorHex,
        string BackgroundEndColorHex,
        string FontColorHex);

    private sealed class StoryCardItem : INotifyPropertyChanged
    {
        private MobileStorySummary _story;

        public StoryCardItem(MobileStorySummary story, ProgressiveImageRequest imageRequest)
        {
            _story = story;
            ImageRequest = imageRequest;
        }

        public MobileStorySummary Story => _story;
        public string Title => _story.Title;
        public ProgressiveImageRequest ImageRequest { get; }
        public Color FavoriteColor => _story.IsFavorite ? Color.FromArgb("#FFE6EF") : Colors.White;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetFavorite(bool isFavorite)
        {
            _story = _story with { IsFavorite = isFavorite };
            Notify(nameof(FavoriteColor));
        }

        private void Notify([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
