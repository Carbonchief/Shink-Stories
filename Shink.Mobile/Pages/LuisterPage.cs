using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Threading;
using Shink.Mobile.Models;
using Shink.Mobile.Navigation;
using Shink.Mobile.Services;

namespace Shink.Mobile.Pages;

public sealed class LuisterPage : ContentPage, IQueryAttributable
{
    private static readonly Color LuisterBackgroundColor = Color.FromArgb("#408D93");
    private const double PageHorizontalPadding = 18;
    private const double CarouselItemSpacing = 14;
    // Android applies ItemSpacing between the header and first item. iOS uses
    // native section insets so its gutter survives parent scrolling/recycling.
    private const double CarouselEdgeSpacerWidth = PageHorizontalPadding - CarouselItemSpacing;

    private static View? BuildCarouselEdgeSpacer() => IsIOS ? null : new BoxView
    {
        WidthRequest = CarouselEdgeSpacerWidth,
        Color = Colors.Transparent
    };
    private static readonly TimeSpan ScrollIdlePollInterval = TimeSpan.FromMilliseconds(100);
    private const long ScrollIdleThresholdMilliseconds = 180;
    // Keep the first feed item below the native-style app bar and the last item
    // above the persistent bottom navigation on every device size.
    private const double FloatingTopBarContentInset = 92;
    private const double BottomBarContentInset = 216;
    private const double BottomBarOverlayHeight = MobileBottomBar.NavigationHeight;
    private const double StoriesHeroHeight = 262;
    private const string OfflineFeedMessage =
        "Jou internet is af. Gaan na \"Aflaai\".";
    private const double PlaylistCarouselImageAspectRatio = 16d / 9d;
    private const string DownloadGlyph = "\uf019";
    private const string DownloadedGlyph = "\uf00c";
    private const int InitialCarouselWarmupItemCount = 3;
    private const double OortjiesPeekWidth = 64;
    private const double OortjiesPeekHeight = 71;
    private const int MaxOortjiesPeeksPerWindow = 2;
    private static readonly TimeSpan OortjiesPeekWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan OortjiesPeekVisibleDuration = TimeSpan.FromMilliseconds(3600);
    private static readonly TimeSpan OortjiesInitialDelayMin = TimeSpan.FromMilliseconds(22000);
    private static readonly TimeSpan OortjiesInitialDelayMax = TimeSpan.FromMilliseconds(58000);
    private static readonly TimeSpan OortjiesNextDelayMin = TimeSpan.FromMilliseconds(78000);
    private static readonly TimeSpan OortjiesNextDelayMax = TimeSpan.FromMilliseconds(178000);
    private static readonly TimeSpan NotificationBadgeRefreshInterval = TimeSpan.FromSeconds(45);
    private static bool IsAndroid => DeviceInfo.Current.Platform == DevicePlatform.Android;
    private static bool IsIOS => DeviceInfo.Current.Platform == DevicePlatform.iOS;
    // The non-virtualized iOS ScrollView eagerly constructed the complete Luister
    // hierarchy, which made iPad focus/layout passes visibly hitch while scrolling.
    // Reuse the established virtualized feed path on both mobile platforms. iOS
    // CollectionView prefetch remains disabled in MauiProgram for handler stability.
    private static bool UsesCollectionViewFeed => IsAndroid || IsIOS;
    private readonly MobileApiClient _apiClient;
    private readonly IServiceProvider _services;
    private readonly MobileAnalyticsService _analytics;
    private readonly SessionState _sessionState;
    private readonly PlaylistPlaybackState _playlistPlaybackState;
    private readonly ContinueListeningState _continueListeningState;
    private readonly StoryPlaybackSession _storyPlaybackSession;
    private readonly IOfflineStoryDownloadService _offlineDownloadService;
    private readonly PlayerTransitionBackdropState _transitionBackdropState;
    private readonly NavigationGate _navigationGate = new();
    private readonly Grid _rootLayout;
    private readonly Grid _topBarOverlay;
    private readonly Grid _bottomBarOverlay;
    private readonly Image _oortjiesPeekMascot;
    private Grid? _menuOverlay;
    private VerticalStackLayout? _content;
    private readonly RefreshView _refreshView;
    private readonly ScrollView? _scrollView;
    private ScrollView? _activeScrollView;
    private readonly CollectionView? _feedView;
    private const string PlaylistPulse = "luister-playlist-pulse";
    private readonly HashSet<Border> _playlistArrows = [];
    private readonly Entry _searchEntry;
    private IReadOnlyList<MobileLuisterSection> _sections = Array.Empty<MobileLuisterSection>();
    private MobileNotificationPage? _notificationPage;
    private MobileSession? _lastRenderedSession;
    private Guid _luisterVisitId;
    private MobileLuisterResponse? _firstVisitCatalogue;
    private Microsoft.Maui.Controls.Window? _visitWindow;
    private readonly MobileStoryAccessRefresh _accessRefresh = new();
    private bool _isLoadingFeed;
    private string? _loadErrorMessage;
    private bool _hasLoaded;
    private long _loadedPlaylistVersion;
    private bool _openingPlaylistPicker;
    private bool _resumePlaylistVisit;
    private CancellationTokenSource? _personalSectionRefresh;
    private string? _personalSectionOwner;
    private bool _isPageActive;
    private bool _isPageActivityReady;
    private bool _isSearchVisible;
    private bool _isRefreshingNotifications;
    private readonly Border _floatingTopBarHost;
    private readonly ContentView _bottomBarHost;
    private IDispatcherTimer? _notificationRefreshTimer;
    private IDispatcherTimer? _oortjiesPeekTimer;
    private IDispatcherTimer? _oortjiesHideTimer;
    private IDispatcherTimer? _scrollIdleTimer;
    private CancellationTokenSource? _imageWarmupCancellation;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _searchDebounceCancellation;
    private CancellationTokenSource? _pageActivityCancellation;
    private readonly HashSet<string> _favoriteRequestsInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WeakReference<IFavoriteStateTarget>> _favoriteStateTargets = new();
    private readonly HashSet<string> _downloadRequestsInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _downloadedStoryKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WeakReference<IDownloadStateTarget>> _downloadStateTargets = new();
    private readonly List<DateTimeOffset> _recentOortjiesPeekTimes = new();
    private OortjiesPeekSide? _lastOortjiesPeekSide;
    private OortjiesPeekPlacement? _activeOortjiesPeekPlacement;
    private bool _isOortjiesPeekVisible;
    private bool _isPageEventsSubscribed;
    private bool _hasStartedKaraktersDestinationWarmup;
    private string? _pendingSurface;
    private bool _isApplyingPendingSurface;
    private bool _pendingSurfaceDispatchQueued;
    private Task? _pageActivityStartTask;
    private double _lastResponsiveWidth = -1;
    private bool _responsiveRenderQueued;
    private bool _isImageWarmupActive;
    private bool _shouldResumeImageWarmupAfterScroll;
    private long _lastScrollEventTick;
    public LuisterPage(
        MobileApiClient apiClient,
        IServiceProvider services,
        MobileAnalyticsService analytics,
        SessionState sessionState,
        PlaylistPlaybackState playlistPlaybackState,
        ContinueListeningState continueListeningState,
        StoryPlaybackSession storyPlaybackSession,
        IOfflineStoryDownloadService offlineDownloadService,
        PlayerTransitionBackdropState transitionBackdropState)
    {
        _apiClient = apiClient;
        _services = services;
        _analytics = analytics;
        _sessionState = sessionState;
        _playlistPlaybackState = playlistPlaybackState;
        _continueListeningState = continueListeningState;
        _storyPlaybackSession = storyPlaybackSession;
        _offlineDownloadService = offlineDownloadService;
        _transitionBackdropState = transitionBackdropState;
        Title = "Luister";
        BackgroundColor = LuisterBackgroundColor;
        SafeAreaEdges = SafeAreaEdges.None;
        Shell.SetNavBarIsVisible(this, false);

        _searchEntry = new Entry
        {
            Placeholder = "Soek stories",
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
            Keyboard = Keyboard.Text,
            TextColor = Color.FromArgb("#243238"),
            PlaceholderColor = Color.FromArgb("#7C817C")
        };
        _searchEntry.TextChanged += (_, _) => QueueSearchRender();

        if (UsesCollectionViewFeed)
        {
            _feedView = new CollectionView
            {
                AutomationId = "luister-feed",
                Background = Brush.Transparent,
                ItemsSource = Array.Empty<LuisterFeedItem>(),
                ItemSizingStrategy = ItemSizingStrategy.MeasureAllItems,
                SelectionMode = SelectionMode.None,
                ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
                {
                    ItemSpacing = 14
                },
                // Both mobile handlers recycle the repeated rich playlist rows.
                // Rebuilding the complete showcase and nested carousel when an
                // Android row enters the viewport interrupts an active fling.
                ItemTemplate = new LuisterFeedTemplateSelector(this),
                Header = BuildStoriesPageHeader(),
                Footer = new BoxView
                {
                    HeightRequest = BottomBarContentInset,
                    Color = Colors.Transparent
                },
                // Keep the feed itself edge-to-edge on Android so a carousel's
                // negative side margin can reach the screen edge. Individual
                // feed items apply the normal page gutter below.
                Margin = Thickness.Zero,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
                VerticalScrollBarVisibility = ScrollBarVisibility.Never
            };
            _feedView.Scrolled += OnFeedViewScrolled;
#if IOS
            _feedView.Loaded += OnFeedFirstLoaded;
#endif
        }
        else
        {
            _content = new VerticalStackLayout
            {
                SafeAreaEdges = new SafeAreaEdges(
                    SafeAreaRegions.None,
                    SafeAreaRegions.Container,
                    SafeAreaRegions.None,
                    SafeAreaRegions.None),
                Padding = new Thickness(0, 0, 0, 28),
                Spacing = 16
            };
            _scrollView = new ScrollView
            {
                SafeAreaEdges = SafeAreaEdges.None,
                Background = Brush.Transparent,
                Content = _content
            };
            _scrollView.Scrolled += OnScrollViewScrolled;
        }

        _refreshView = new RefreshView
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Background = Brush.Transparent,
            Content = UsesCollectionViewFeed ? _feedView : _scrollView,
            Command = new Command(() => _ = TriggerRefreshAsync())
        };

        _topBarOverlay = new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(
                SafeAreaRegions.Container,
                SafeAreaRegions.Container,
                SafeAreaRegions.Container,
                SafeAreaRegions.None),
            BackgroundColor = Colors.Transparent,
            Padding = new Thickness(0, 0, 0, 16),
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Start,
            InputTransparent = false,
            ZIndex = 100
        };
        var topBarBackdropLayer = MobileTopBar.BuildStoriesBackdropLayer(_topBarOverlay);

        _floatingTopBarHost = new Border
        {
            BackgroundColor = Colors.Transparent,
            StrokeThickness = 0,
            Padding = 0,
            Margin = Thickness.Zero,
            HeightRequest = 62,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Start,
            InputTransparent = false,
            ZIndex = 101
        };
        _topBarOverlay.Children.Add(_floatingTopBarHost);

        _bottomBarOverlay = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.End,
            HeightRequest = BottomBarOverlayHeight,
            InputTransparent = false,
            ZIndex = 100
        };
        _bottomBarHost = new ContentView
        {
            Content = MobileBottomBar.Build(this, "listen", OpenStoriesSearchAsync),
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.End,
            HeightRequest = BottomBarOverlayHeight,
            ZIndex = 101
        };
        _bottomBarOverlay.Children.Add(_bottomBarHost);

        var nowPlayingBar = new PersistentNowPlayingBar(_storyPlaybackSession)
        {
            Margin = new Thickness(10, 0, 10, 124),
            ZIndex = 120
        };

        _oortjiesPeekMascot = new Image
        {
            Source = "oortjies_website.png",
            Aspect = Aspect.AspectFit,
            WidthRequest = OortjiesPeekWidth,
            HeightRequest = OortjiesPeekHeight,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Opacity = 0,
            IsVisible = false,
            ZIndex = 230,
            Shadow = BuildScrollContentShadow(new SolidColorBrush(Color.FromArgb("#303032")), new Point(0, 10), 16, 0.20f)
        };
        var oortjiesTap = new TapGestureRecognizer();
        oortjiesTap.Tapped += (_, _) => HideOortjiesPeekMascot(jump: true);
        _oortjiesPeekMascot.GestureRecognizers.Add(oortjiesTap);

        _rootLayout = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            BackgroundColor = LuisterBackgroundColor,
            Children =
            {
                _refreshView,
                topBarBackdropLayer,
                _topBarOverlay,
                _bottomBarOverlay,
                nowPlayingBar,
                _oortjiesPeekMascot
            }
        };
        Content = _rootLayout;
        RenderFloatingTopBar();
        RenderLoadingState();
        Loaded += (_, _) => _ = StartPageActivityAsync();
        HandlerChanged += (_, _) =>
        {
            if (!_isPageActive || !_hasLoaded)
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_isPageActive && _hasLoaded)
                {
                    RenderContent();
                }
            });
        };
        SizeChanged += (_, _) => HandleResponsiveSizeChanged();
        HandleResponsiveSizeChanged();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await StartPageActivityAsync();
        QueuePendingSurfaceApplication();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("surface", out var value))
        {
            return;
        }

        var surface = Uri.UnescapeDataString(value?.ToString() ?? string.Empty);
        if (surface != "search")
        {
            return;
        }

        _pendingSurface = surface;
        QueuePendingSurfaceApplication();
    }

    private void QueuePendingSurfaceApplication()
    {
        if (!_isPageActive ||
            !_isPageActivityReady ||
            string.IsNullOrWhiteSpace(_pendingSurface) ||
            _pendingSurfaceDispatchQueued ||
            _isApplyingPendingSurface)
        {
            return;
        }

        _pendingSurfaceDispatchQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _pendingSurfaceDispatchQueued = false;
            _ = ApplyPendingSurfaceAsync();
        });
    }

    private async Task ApplyPendingSurfaceAsync()
    {
        if (!_isPageActive ||
            !_isPageActivityReady ||
            _isApplyingPendingSurface ||
            string.IsNullOrWhiteSpace(_pendingSurface) ||
            !ReferenceEquals(Shell.Current.CurrentPage, this))
        {
            return;
        }

        // ApplyQueryAttributes can run before Shell has completed the page
        // transition. Give Shell one dispatcher turn before changing the page.
        await Task.Yield();
        if (!_isPageActive || !ReferenceEquals(Shell.Current.CurrentPage, this))
        {
            return;
        }

        var surface = _pendingSurface;
        _pendingSurface = null;
        _isApplyingPendingSurface = true;
        try
        {
            if (surface != "search")
            {
                return;
            }

            if (!_isSearchVisible)
            {
                await ToggleSearchAsync();
            }
        }
        catch (Exception ex)
        {
            _analytics.TrackException(ex, "mobile_surface_failed");
        }
        finally
        {
            _isApplyingPendingSurface = false;
            QueuePendingSurfaceApplication();
        }
    }

    private async Task StartPageActivityAsync()
    {
        if (_isPageActivityReady)
        {
            return;
        }

        if (_pageActivityStartTask is not null)
        {
            try
            {
                await _pageActivityStartTask;
            }
            catch (Exception ex)
            {
                _analytics.TrackException(ex, "mobile_page_activity_start_failed");
            }

            return;
        }

        var startTask = StartPageActivityCoreAsync();
        _pageActivityStartTask = startTask;
        try
        {
            await startTask;
            if (_isPageActive)
            {
                _isPageActivityReady = true;
                QueuePendingSurfaceApplication();
            }
        }
        catch (Exception ex)
        {
            _analytics.TrackException(ex, "mobile_page_activity_start_failed");
        }
        finally
        {
            if (ReferenceEquals(_pageActivityStartTask, startTask))
            {
                _pageActivityStartTask = null;
            }
        }
    }

    private async Task StartPageActivityCoreAsync()
    {
        if (_isPageActive)
        {
            return;
        }

        _isPageActive = true;
        StartPlaylistPulse();
        RemoveOtherListenersPlaylists(_sessionState.Current);
        var returningFromPicker = _resumePlaylistVisit;
        _resumePlaylistVisit = false;
        if (!returningFromPicker) BeginLuisterVisit();
        _isPageActivityReady = false;
        _pageActivityCancellation?.Cancel();
        _pageActivityCancellation?.Dispose();
        _pageActivityCancellation = new CancellationTokenSource();
        SubscribePageEvents();
        _ = RefreshDownloadedStoryKeysAsync(_pageActivityCancellation.Token);
        if (!IsIOS) StartKaraktersDestinationWarmup(_pageActivityCancellation.Token);
        if (!_hasLoaded)
        {
            await LoadAsync();
        }
        else
        {
            await RefreshStoryAccessAsync();
            _ = RefreshPersonalSectionAsync();
            if (!returningFromPicker) _ = RefreshVisibleStateAfterNavigationAsync(_pageActivityCancellation.Token);
        }

        if (!_isPageActive)
        {
            return;
        }

        if (IsIOS) StartKaraktersDestinationWarmup(_pageActivityCancellation.Token);
        StartNotificationRefreshTimer();
        StartOortjiesPeekMascot();
    }

    internal async Task OpenPlaylistPickerAsync(PlaylistAddSheet sheet)
    {
        _openingPlaylistPicker = true;
        try { await Navigation.PushModalAsync(sheet, animated: false); }
        finally { _openingPlaylistPicker = false; }
    }

    protected override void OnDisappearing()
    {
        _resumePlaylistVisit = _openingPlaylistPicker || Navigation.ModalStack.LastOrDefault() is PlaylistAddSheet;
        _isPageActive = false;
        _isPageActivityReady = false;
        StopPlaylistPulse();
        StopNotificationRefreshTimer();
        UnsubscribePageEvents();
        _loadCancellation?.Cancel();
        _imageWarmupCancellation?.Cancel();
        _scrollIdleTimer?.Stop();
        _shouldResumeImageWarmupAfterScroll = false;
        _searchDebounceCancellation?.Cancel();
        _pageActivityCancellation?.Cancel();
        HideMenu();
        StopOortjiesPeekMascot();
        base.OnDisappearing();
    }

    private void BeginLuisterVisit()
    {
        _luisterVisitId = Guid.NewGuid();
        if (_firstVisitCatalogue is { } catalogue)
        {
            ApplyLuisterResponse(catalogue);
            RenderContent();
        }
    }

    private void OnLuisterWindowResumed(object? sender, EventArgs args)
    {
        StartPlaylistPulse();
        BeginLuisterVisit();
    }

#if ANDROID
    internal const int AndroidFeedCacheSize = 8;
#endif

    private void OnLuisterWindowStopped(object? sender, EventArgs args)
    {
        StopPlaylistPulse();
#if ANDROID
        if (_feedView?.Handler?.PlatformView is not AndroidX.RecyclerView.Widget.RecyclerView feed ||
            feed.IsComputingLayout) return;

        // Evict detached rows (including nested carousels) only while hidden.
        // Keep the attached viewport and normal fling cache on return.
        feed.SetItemViewCacheSize(0);
        feed.GetRecycledViewPool().Clear();
        feed.SetItemViewCacheSize(AndroidFeedCacheSize);
#endif
    }

    private void SubscribePageEvents()
    {
        if (_isPageEventsSubscribed)
        {
            return;
        }

        _visitWindow = Window;
        if (_visitWindow is not null) _visitWindow.Resumed += OnLuisterWindowResumed;
        if (_visitWindow is not null) _visitWindow.Stopped += OnLuisterWindowStopped;
        _apiClient.PersonalPlaylistsChanged += OnPersonalPlaylistsChanged;
        _apiClient.NewNotificationsAvailable += OnNewNotificationsAvailable;
        _continueListeningState.Changed += OnContinueListeningChanged;
        _offlineDownloadService.DownloadsChanged += OnDownloadsChanged;
        _sessionState.Changed += OnSessionStateChanged;
        Shell.Current.Navigated += OnShellNavigated;
        _isPageEventsSubscribed = true;
    }

    private void UnsubscribePageEvents()
    {
        if (!_isPageEventsSubscribed)
        {
            return;
        }

        if (_visitWindow is not null) _visitWindow.Resumed -= OnLuisterWindowResumed;
        if (_visitWindow is not null) _visitWindow.Stopped -= OnLuisterWindowStopped;
        _visitWindow = null;
        _apiClient.PersonalPlaylistsChanged -= OnPersonalPlaylistsChanged;
        _apiClient.NewNotificationsAvailable -= OnNewNotificationsAvailable;
        _continueListeningState.Changed -= OnContinueListeningChanged;
        _offlineDownloadService.DownloadsChanged -= OnDownloadsChanged;
        _sessionState.Changed -= OnSessionStateChanged;
        Shell.Current.Navigated -= OnShellNavigated;
        _isPageEventsSubscribed = false;
    }

    private void OnShellNavigated(object? sender, ShellNavigatedEventArgs args)
    {
        if (_isPageActive &&
            _isPageActivityReady &&
            ReferenceEquals(Shell.Current.CurrentPage, this))
        {
            QueuePendingSurfaceApplication();
        }
    }

    private void OnNewNotificationsAvailable(int count)
    {
        if (!_isPageActive)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() => _ = RefreshNotificationsInBackgroundAsync());
    }

    private void OnContinueListeningChanged(ContinueListeningItem? item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_isPageActive && _hasLoaded)
            {
                RenderPlaylistContent();
            }
        });
    }

    private void OnDownloadsChanged(object? sender, EventArgs args)
    {
        if (!_isPageActive)
        {
            return;
        }

        _ = RefreshDownloadedStoryKeysAsync(_pageActivityCancellation?.Token ?? default);
    }

    private void OnSessionStateChanged(MobileSession session)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_isPageActive)
            {
                return;
            }

            RemoveOtherListenersPlaylists(session);
            if (!session.IsSignedIn)
            {
                _notificationPage = null;
            }

            // A chrome/favourite render can already have seen the new session
            // while the catalogue still contains locks fetched before payment.
            _ = RefreshStoryAccessAsync();
            if (IsFeedSessionEquivalent(_lastRenderedSession, session))
            {
                // The session endpoint commonly returns the same state already
                // used for the cached first render. Refresh only the lightweight
                // chrome instead of rebuilding every native carousel.
                RenderFloatingTopBar();
            }
            else if (IsFeedAccessEquivalent(_lastRenderedSession, session))
            {
                // A favourite response updates SessionState. Keep the existing
                // CollectionView and its nested carousels alive, then update only
                // matching realised heart controls so the page does not flash.
                ApplyFavoriteSessionState(_lastRenderedSession!, session);
                RenderFloatingTopBar();
            }
            else
            {
                RenderFloatingTopBar();
            }
            if (session.IsSignedIn)
            {
                _ = RefreshNotificationsInBackgroundAsync();
            }
        });
    }

    private async Task LoadAsync(bool forceRefresh = false)
    {
        if (_hasLoaded && !forceRefresh)
        {
            RenderContent();
            return;
        }

        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var loadCancellation = _loadCancellation;
        var cancellationToken = loadCancellation.Token;
        _isLoadingFeed = true;
        var renderedCachedData = false;
        var shouldRefreshAccess = false;
        try
        {
            renderedCachedData = !forceRefresh && await TryRenderCachedLuisterAsync(cancellationToken);
            if (!renderedCachedData)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (_isPageActive && !cancellationToken.IsCancellationRequested) RenderLoadingState();
                });
            }
            await _apiClient.GetSessionAsync(cancellationToken);
            var requestedSession = _sessionState.Current;
            var playlistVersion = _apiClient.PersonalPlaylistVersion;
            var response = await _apiClient.GetLuisterAsync(cancellationToken, _luisterVisitId);
            if (cancellationToken.IsCancellationRequested || !_isPageActive)
            {
                return;
            }

            if (response is null)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!_isPageActive || cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    RenderNoticeState(OfflineFeedMessage);
                });
                return;
            }

            shouldRefreshAccess = true;
            if (!MobileStoryAccessRefresh.HasSameAccess(requestedSession, _sessionState.Current))
            {
                return;
            }
            _loadedPlaylistVersion = playlistVersion;
            var previousSections = _sections;
            ApplyLuisterResponse(response);
            _accessRefresh.MarkRefreshed(requestedSession);
            if (UsesCollectionViewFeed && renderedCachedData && IsFeedSessionEquivalent(_lastRenderedSession, requestedSession)
                && MobileLuisterSection.SameFeed(previousSections, _sections))
            {
                // Keep the visible carousels and their scroll offsets during a no-op refresh.
                _ = RefreshNotificationsInBackgroundAsync();
                return;
            }
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_isPageActive || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RenderContent();
            });
            StartImageWarmup();
            _ = RefreshNotificationsInBackgroundAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (cancellationToken.IsCancellationRequested || !_isPageActive)
            {
                return;
            }

            if (renderedCachedData)
            {
                return;
            }

            _sections = Array.Empty<MobileLuisterSection>();
            _loadErrorMessage = OfflineFeedMessage;
            _hasLoaded = true;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_isPageActive || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RenderContent();
            });
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, loadCancellation))
            {
                _isLoadingFeed = false;
                await MainThread.InvokeOnMainThreadAsync(() => _refreshView.IsRefreshing = false);
                if (_isPageActive && (shouldRefreshAccess || cancellationToken.IsCancellationRequested))
                {
                    await RefreshStoryAccessAsync();
                    _ = RefreshPersonalSectionAsync();
                }
            }
        }
    }

    private async Task RefreshStoryAccessAsync()
    {
        if (!_isPageActive || _isLoadingFeed) return;
        try
        {
            long playlistVersion = 0;
            await _accessRefresh.RefreshAsync(
                () => _sessionState.Current,
                token =>
                {
                    playlistVersion = _apiClient.PersonalPlaylistVersion;
                    return _apiClient.GetLuisterAsync(token, _luisterVisitId);
                },
                response =>
                {
                    _loadedPlaylistVersion = playlistVersion;
                    ApplyLuisterResponse(response);
                    RenderContent();
                    if (playlistVersion != _apiClient.PersonalPlaylistVersion) _ = RefreshPersonalSectionAsync();
                },
                _pageActivityCancellation?.Token ?? default);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _analytics.TrackRecoverableFailure(ex, "mobile_story_access_refresh");
        }
    }

    private async Task<bool> TryRenderCachedLuisterAsync(CancellationToken cancellationToken)
    {
        try
        {
            // The account-specific cache key needs the email restored from secure storage.
            if (_sessionState.Current.IsSignedIn && string.IsNullOrWhiteSpace(_sessionState.Current.Email))
            {
                await _sessionState.HydrateSensitiveCacheAsync().WaitAsync(cancellationToken);
                if (_sessionState.Current.IsSignedIn && string.IsNullOrWhiteSpace(_sessionState.Current.Email))
                    return false;
            }
            var requestedSession = _sessionState.Current;
            var cachedResponse = await _apiClient.GetCachedLuisterAsync(cancellationToken);
            if (!MobileStoryAccessRefresh.HasSameAccess(requestedSession, _sessionState.Current) || cachedResponse is null || cancellationToken.IsCancellationRequested || !_isPageActive)
            {
                return false;
            }

            ApplyLuisterResponse(cachedResponse);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_isPageActive || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RenderContent();
            });
            StartImageWarmup();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyLuisterResponse(MobileLuisterResponse response)
    {
        _firstVisitCatalogue = response.FirstGratisVisitId == _luisterVisitId ? response : null;
        var sections = response.GetSectionsForVisit(_luisterVisitId);
        _personalSectionOwner = _sessionState.Current.Email;
        _sections = ApplyCurrentFavoriteState(sections);
        _loadErrorMessage = null;
        _hasLoaded = true;
    }

    private void RemoveOtherListenersPlaylists(MobileSession session)
    {
        if (session.IsSignedIn && string.Equals(session.Email, _personalSectionOwner, StringComparison.OrdinalIgnoreCase)) return;
        if (!_sections.Any(IsMyStoriesSection)) return;
        _sections = _sections.Where(section => !IsMyStoriesSection(section)).ToArray();
        _firstVisitCatalogue = null;
        RenderPlaylistContent();
    }

    private void OnPersonalPlaylistsChanged() =>
        MainThread.BeginInvokeOnMainThread(() => _ = RefreshPersonalSectionAsync());

    private async Task RefreshPersonalSectionAsync()
    {
        var version = _apiClient.PersonalPlaylistVersion;
        var session = _sessionState.Current;
        if (!_hasLoaded || !_isPageActive || _isLoadingFeed || !session.IsSignedIn ||
            _pageActivityCancellation is null || version == _loadedPlaylistVersion ||
            !string.Equals(_personalSectionOwner, session.Email, StringComparison.OrdinalIgnoreCase)) return;

        _personalSectionRefresh?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_pageActivityCancellation.Token);
        _personalSectionRefresh = request;
        try
        {
            var result = await _apiClient.GetPersonalPlaylistSectionAsync(request.Token);
            if (result?.Sections is null || request.IsCancellationRequested || version != _apiClient.PersonalPlaylistVersion ||
                !MobileStoryAccessRefresh.HasSameAccess(session, _sessionState.Current)) return;

            var updated = result.Sections.FirstOrDefault(IsMyStoriesSection);
            if (!MobileLuisterSection.SamePersonalCards(_sections.FirstOrDefault(IsMyStoriesSection), updated))
            {
                _sections = MobileLuisterSection.WithPersonalSection(_sections, updated, session.HasPaidSubscription, _firstVisitCatalogue is not null);
                if (_firstVisitCatalogue is { } firstVisit)
                    _firstVisitCatalogue = firstVisit with { Sections = MobileLuisterSection.WithPersonalSection(
                        firstVisit.Sections ?? [], updated, session.HasPaidSubscription, firstVisit: false) };
                UpdatePersonalPlaylistRow();
            }
            _loadedPlaylistVersion = version;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { _analytics.TrackRecoverableFailure(ex, "mobile_personal_section_refresh"); }
        finally
        {
            if (ReferenceEquals(_personalSectionRefresh, request)) _personalSectionRefresh = null;
        }
    }

    private async Task RefreshVisibleStateAfterNavigationAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Do not let background session work run inside the Shell switch.
            await Task.Delay(120, cancellationToken);
            await RefreshSessionInBackgroundAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TriggerRefreshAsync()
    {
        try
        {
            await LoadAsync(forceRefresh: true);
        }
        catch
        {
            await MainThread.InvokeOnMainThreadAsync(() => _refreshView.IsRefreshing = false);
        }
    }

    private async Task RefreshSessionInBackgroundAsync()
    {
        var cancellationToken = _pageActivityCancellation?.Token ?? default;
        try
        {
            await _apiClient.GetSessionAsync(cancellationToken);
            MainThread.BeginInvokeOnMainThread(RenderFloatingTopBar);
            await RefreshNotificationsInBackgroundAsync();
        }
        catch
        {
            // Keep cached Luister content visible if session refresh is temporarily unavailable.
        }
    }

    private void RenderContent()
    {
        if (!_hasLoaded || !_isPageActive || Handler is null)
        {
            return;
        }

        try
        {
            RenderFloatingTopBar();
            RenderBottomBar();
            if (UsesCollectionViewFeed)
            {
                RenderPlaylistContent();
            }
            else
            {
                RebuildIOSFeedRoot();
            }

            _lastRenderedSession = _sessionState.Current;
        }
        catch (ObjectDisposedException)
        {
            _isPageActive = false;
        }
    }

    private static bool IsFeedSessionEquivalent(MobileSession? previous, MobileSession current)
    {
        if (!IsFeedAccessEquivalent(previous, current))
        {
            return false;
        }

        var previousFavorites = new HashSet<string>(
            previous!.FavoriteStorySlugs,
            StringComparer.OrdinalIgnoreCase);
        return previousFavorites.SetEquals(current.FavoriteStorySlugs);
    }

    private static bool IsFeedAccessEquivalent(MobileSession? previous, MobileSession current) =>
        MobileStoryAccessRefresh.HasSameAccess(previous, current);

    private void ApplyFavoriteSessionState(MobileSession previous, MobileSession current)
    {
        var previousFavorites = (previous.FavoriteStorySlugs ?? Array.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var currentFavorites = (current.FavoriteStorySlugs ?? Array.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var slug in previousFavorites.Union(currentFavorites, StringComparer.OrdinalIgnoreCase))
        {
            if (previousFavorites.Contains(slug) == currentFavorites.Contains(slug))
            {
                continue;
            }

            var isFavorite = currentFavorites.Contains(slug);
            UpdateFavoriteState(slug, isFavorite);
            UpdateVisibleFavoriteState(slug, isFavorite);
        }

        _lastRenderedSession = current;
    }

    private void RegisterFavoriteStateTarget(IFavoriteStateTarget target)
    {
        _favoriteStateTargets.RemoveAll(reference => !reference.TryGetTarget(out _));
        _favoriteStateTargets.Add(new WeakReference<IFavoriteStateTarget>(target));
    }

    private void RegisterDownloadStateTarget(IDownloadStateTarget target)
    {
        _downloadStateTargets.RemoveAll(reference => !reference.TryGetTarget(out _));
        _downloadStateTargets.Add(new WeakReference<IDownloadStateTarget>(target));
    }

    private OfflineDownloadState ResolveDownloadState(MobileStorySummary story)
    {
        var key = BuildDownloadRequestKey(story);
        if (_downloadRequestsInFlight.Contains(key))
        {
            return OfflineDownloadState.Downloading;
        }

        return _downloadedStoryKeys.Contains(key)
            ? OfflineDownloadState.Downloaded
            : OfflineDownloadState.NotDownloaded;
    }

    private void RefreshVisibleDownloadStates()
    {
        for (var index = _downloadStateTargets.Count - 1; index >= 0; index--)
        {
            var reference = _downloadStateTargets[index];
            if (!reference.TryGetTarget(out var target))
            {
                _downloadStateTargets.RemoveAt(index);
                continue;
            }

            target.RefreshDownloadState();
        }
    }

    private async Task RefreshDownloadedStoryKeysAsync(CancellationToken cancellationToken)
    {
        try
        {
            var downloads = await _offlineDownloadService.GetPlayableDownloadsAsync(cancellationToken);
            var downloadedKeys = downloads
                .Select(download => BuildDownloadRequestKey(download.Slug, download.Source))
                .ToArray();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _downloadedStoryKeys.Clear();
                foreach (var key in downloadedKeys)
                {
                    _downloadedStoryKeys.Add(key);
                }

                RefreshVisibleDownloadStates();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _analytics.TrackException(ex, "mobile_carousel_download_state_failed");
        }
    }

    private MobileStorySummary ResolveCurrentFavoriteState(MobileStorySummary story)
    {
        var isFavorite = (_sessionState.Current.FavoriteStorySlugs ?? Array.Empty<string>())
            .Contains(story.Slug, StringComparer.OrdinalIgnoreCase);
        return story with { IsFavorite = isFavorite };
    }

    private void UpdateVisibleFavoriteState(string slug, bool isFavorite)
    {
        for (var index = _favoriteStateTargets.Count - 1; index >= 0; index--)
        {
            var reference = _favoriteStateTargets[index];
            if (!reference.TryGetTarget(out var target))
            {
                _favoriteStateTargets.RemoveAt(index);
                continue;
            }

            target.UpdateFavoriteState(slug, isFavorite);
        }
    }

    private void RenderLoadingState()
    {
        if (UsesCollectionViewFeed)
        {
            ReplaceFeedItems(new[] { LuisterFeedItem.Loading() });
            return;
        }

        _content!.Children.Clear();
        _content.Children.Add(BuildStoriesPageHeader());
        _content.Children.Add(new ActivityIndicator { IsRunning = true, Color = Color.FromArgb("#0F766E") });
    }

    private void RenderNoticeState(string message)
    {
        if (UsesCollectionViewFeed)
        {
            ReplaceFeedItems(new[] { LuisterFeedItem.Notice(message) });
            return;
        }

        _content!.Children.Clear();
        _content.Children.Add(BuildStoriesPageHeader());
        _content.Children.Add(new Label { Text = message, Margin = new Thickness(PageHorizontalPadding, 0) });
    }

    private void RebuildIOSFeedRoot()
    {
        var content = new VerticalStackLayout
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Padding = new Thickness(0, 0, 0, BottomBarContentInset),
            Spacing = 16
        };
        content.Children.Add(BuildStoriesPageHeader());
        var feedContent = new VerticalStackLayout
        {
            Padding = new Thickness(PageHorizontalPadding, 0),
            Spacing = 16
        };
        foreach (var item in BuildFeedItems())
        {
            feedContent.Children.Add(BuildFeedItemContent(item));
        }
        content.Children.Add(feedContent);

        var scrollView = new ScrollView
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Background = Brush.Transparent,
            Content = content
        };
        scrollView.Scrolled += OnScrollViewScrolled;
        _activeScrollView = scrollView;
        _refreshView.Content = scrollView;
    }

    private void RenderFloatingTopBar()
    {
        _floatingTopBarHost.Content = BuildLuisterTopBar();
        _floatingTopBarHost.TranslationY = 0;
        _floatingTopBarHost.Opacity = 1;
        _floatingTopBarHost.InputTransparent = false;
        _topBarOverlay.InputTransparent = false;
    }

#if IOS
    private UIKit.UICollectionView? NativeFeed =>
        (_feedView?.Handler?.PlatformView as UIKit.UIView)?.NextResponder is UIKit.UICollectionViewController controller
            ? controller.CollectionView
            : null;

    private void OnFeedFirstLoaded(object? sender, EventArgs args)
    {
        _feedView!.Loaded -= OnFeedFirstLoaded;
        ShowFeedHeaderAfterLayout();
    }

    private void ShowFeedHeaderAfterLayout()
    {
        _feedView!.Dispatcher.Dispatch(() =>
        {
            // MAUI places the hero above item zero in the native collection inset.
            if (NativeFeed is { Dragging: false, Decelerating: false, Tracking: false } collection)
            {
                collection.LayoutIfNeeded();
                collection.SetContentOffset(
                    new CoreGraphics.CGPoint(collection.ContentOffset.X, -collection.AdjustedContentInset.Top),
                    animated: false);
            }
        });
    }
#endif

    private void OnFeedViewScrolled(object? sender, ItemsViewScrolledEventArgs args)
    {
        QueueLuisterScrollUpdate();
    }

    private void OnScrollViewScrolled(object? sender, ScrolledEventArgs args) =>
        QueueLuisterScrollUpdate();

    private void QueueLuisterScrollUpdate()
    {
        _lastScrollEventTick = Environment.TickCount64;

        if (_scrollIdleTimer is null)
        {
            _scrollIdleTimer = Dispatcher.CreateTimer();
            _scrollIdleTimer.Interval = ScrollIdlePollInterval;
            _scrollIdleTimer.Tick += OnScrollIdleTimerTick;
        }

        PauseImageWarmupForScroll();
        if (_scrollIdleTimer.IsRunning)
        {
            return;
        }

        _scrollIdleTimer.Start();
    }

    private void OnScrollIdleTimerTick(object? sender, EventArgs args)
    {
        if (Environment.TickCount64 - _lastScrollEventTick < ScrollIdleThresholdMilliseconds)
        {
            return;
        }

        _scrollIdleTimer?.Stop();
        ResumeImageWarmupAfterScroll();
    }

    private void RenderBottomBar()
    {
        _bottomBarHost.Content = MobileBottomBar.Build(
            this,
            _isSearchVisible || !string.IsNullOrWhiteSpace(_searchEntry.Text) ? "search" : "listen",
            OpenStoriesSearchAsync);
    }

    private Task ToggleSearchAsync()
    {
        _isSearchVisible = !_isSearchVisible;
        _ = ResetScrollPositionAsync();
        RenderContent();
        if (_isSearchVisible)
        {
            MainThread.BeginInvokeOnMainThread(() => _searchEntry.Focus());
        }

        return Task.CompletedTask;
    }

    private static Task OpenStoriesSearchAsync() =>
        Shell.Current.GoToAsync(nameof(SearchPage), animate: false);

    private void RenderPlaylistContent()
    {
        if (!_isPageActive)
        {
            return;
        }

        _searchDebounceCancellation?.Cancel();
        var nextItems = BuildFeedItems();
        if (UsesCollectionViewFeed)
        {
            ReplaceFeedItems(nextItems);
        }
        else
        {
            RebuildIOSFeedRoot();
        }
    }

    private List<LuisterFeedItem> BuildFeedItems()
    {
        var nextItems = new List<LuisterFeedItem>();
        if (_isSearchVisible || !string.IsNullOrWhiteSpace(_searchEntry.Text))
        {
            nextItems.Add(LuisterFeedItem.Search());
        }

        if (_continueListeningState.Current is not null)
        {
            nextItems.Add(LuisterFeedItem.ContinueListening());
        }

        var filteredSections = FilterSections(_sections, _searchEntry.Text).ToArray();
        if (filteredSections.Length == 0)
        {
            nextItems.Add(LuisterFeedItem.Notice(string.IsNullOrWhiteSpace(_loadErrorMessage)
                ? "Geen stories pas by jou soektog nie."
                : _loadErrorMessage));
            return nextItems;
        }

        // Count within each shape. Inserting the resume card or a personal
        // playlist group must not change the pool for a story carousel.
        var groups = 0;
        var featured = 0;
        var compact = 0;
        foreach (var section in filteredSections)
        {
            if (IsPlaylistCarousel(section))
            {
                nextItems.Add(LuisterFeedItem.PlaylistShowcase(section, groups++));
                continue;
            }

            if (section.Playlist is not null)
            {
                var index = ShouldShowPlaylistShowcase(section.Playlist) ? featured++ : compact++;
                nextItems.Add(LuisterFeedItem.PlaylistSection(section.Playlist, index));
            }
        }

        if (!_sessionState.Current.IsSignedIn)
            nextItems.Add(LuisterFeedItem.Account());

        return nextItems;
    }

    private void HandleResponsiveSizeChanged()
    {
        var width = MobileResponsiveLayout.ResolveWidth(Width);
        if (IsAndroid)
        {
            var phoneChromeWidth = Math.Max(280, width - 36);
            _floatingTopBarHost.WidthRequest = phoneChromeWidth;
            _floatingTopBarHost.MaximumWidthRequest = phoneChromeWidth;
            _floatingTopBarHost.HorizontalOptions = LayoutOptions.Center;
        }
        else
        {
            MobileResponsiveLayout.ApplyStoriesTopBar(_floatingTopBarHost, width, 1040);
        }

        if (_lastResponsiveWidth < 0)
        {
            _lastResponsiveWidth = width;
            return;
        }

        if (Math.Abs(width - _lastResponsiveWidth) < 32 ||
            !_hasLoaded ||
            !_isPageActive ||
            _responsiveRenderQueued)
        {
            return;
        }

        _lastResponsiveWidth = width;
        _responsiveRenderQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _responsiveRenderQueued = false;
            if (_isPageActive && _hasLoaded)
            {
                RenderContent();
            }
        });
    }

    private View BuildFeedItemView()
    {
        var container = new ContentView
        {
            Padding = new Thickness(PageHorizontalPadding, 0)
        };
        container.BindingContextChanged += (_, _) =>
        {
            container.Content = container.BindingContext is LuisterFeedItem item
                ? BuildFeedItemContent(item)
                : null;
        };
        return container;
    }

    private sealed class LuisterFeedTemplateSelector : DataTemplateSelector
    {
        private readonly DataTemplate _defaultTemplate;
        private readonly DataTemplate _continueListeningTemplate;
        private readonly DataTemplate[] _featured;
        private readonly DataTemplate[] _compact;
        private readonly DataTemplate[] _groups;

        public LuisterFeedTemplateSelector(LuisterPage owner)
        {
            _defaultTemplate = new DataTemplate(owner.BuildFeedItemView);
            _continueListeningTemplate = new DataTemplate(owner.BuildFeedItemView);

            // The iOS handler uses the template ID as part of its reuse identifier.
            // Give the first few rows of each shape a stable cell when scrolling
            // back. All later rows share the last pool, even on large catalogues.
            _featured = Templates(IsIOS ? 5 : 1, () => new ReusablePlaylistSectionView(owner));
            _compact = IsIOS
                ? Templates(10, () => new ReusablePlaylistSectionView(owner, includeShowcase: false))
                : _featured;
            _groups = IsIOS ? Templates(2, owner.BuildFeedItemView) : [_defaultTemplate];
        }

        private static DataTemplate[] Templates(int count, Func<object> create) =>
            Enumerable.Range(0, count).Select(_ => new DataTemplate(create)).ToArray();

        private static DataTemplate SelectRow(DataTemplate[] templates, int index) =>
            templates[Math.Min(index, templates.Length - 1)];

        protected override DataTemplate OnSelectTemplate(object item, BindableObject container) => item switch
        {
            LuisterFeedItem { Kind: LuisterFeedItemKind.ContinueListening } => _continueListeningTemplate,
            LuisterFeedItem { Kind: LuisterFeedItemKind.PlaylistShowcase } group =>
                SelectRow(_groups, group.IndexWithinShape),
            LuisterFeedItem { Kind: LuisterFeedItemKind.PlaylistSection, Playlist: { } playlist } row =>
                SelectRow(ShouldShowPlaylistShowcase(playlist) ? _featured : _compact, row.IndexWithinShape),
            _ => _defaultTemplate
        };
    }

    private sealed class ReusablePlaylistSectionView : ContentView
    {
        private readonly LuisterPage _owner;
        private readonly VerticalStackLayout _section;
        private readonly View _title;
        private readonly Label _description;
        private readonly ReusablePlaylistShowcaseView? _showcase;
        private readonly CollectionView _carousel;
        private MobilePlaylist? _playlist;
        private double _lastWidth = -1;

        public ReusablePlaylistSectionView(LuisterPage owner, bool includeShowcase = true)
        {
            _owner = owner;
            Padding = new Thickness(PageHorizontalPadding, 0);

            _title = owner.BuildPlaylistTitleLink();
            _description = new Label
            {
                FontSize = 14,
                TextColor = Color.FromArgb("#5F5F5F"),
                HorizontalOptions = LayoutOptions.Fill,
                HorizontalTextAlignment = TextAlignment.Center,
                IsVisible = false
            };
            if (includeShowcase)
            {
                _showcase = new ReusablePlaylistShowcaseView(owner) { IsVisible = false };
            }
            _carousel = new LuisterCarouselView
            {
                AutomationId = "luister-carousel",
                EdgeInset = PageHorizontalPadding,
                Margin = new Thickness(-PageHorizontalPadding, 0),
                Header = BuildCarouselEdgeSpacer(),
                Footer = BuildCarouselEdgeSpacer(),
                ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Horizontal)
                {
                    ItemSpacing = CarouselItemSpacing,
                    SnapPointsType = SnapPointsType.None
                },
                HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
                VerticalScrollBarVisibility = ScrollBarVisibility.Never,
                ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem,
                SelectionMode = SelectionMode.None,
                ItemTemplate = new DataTemplate(() => new ReusableStoryCarouselCardView(owner))
            };
            _section = new VerticalStackLayout
            {
                Spacing = 10,
                Children = { _title, _description }
            };
            if (_showcase is not null) _section.Add(_showcase);
            _section.Add(_carousel);
            // Descendants receive their data explicitly. Propagating the outer
            // feed item through every nested cell first causes redundant binds.
            if (IsIOS) _section.BindingContext = null;
            Content = _section;
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is LuisterFeedItem
                {
                    Kind: LuisterFeedItemKind.PlaylistSection,
                    Playlist: { } playlist
                })
            {
                Bind(playlist);
                return;
            }

            _playlist = null;
            _title.BindingContext = null;
            _carousel.ItemsSource = null;
            _showcase?.Clear();
            IsVisible = false;
        }

        private void Bind(MobilePlaylist playlist)
        {
            IsVisible = true;
            MobileResponsiveLayout.ApplyCenteredContent(_section, _owner.Width, 1100);
            _title.BindingContext = playlist;
            _description.Text = playlist.Description ?? string.Empty;
            _description.IsVisible = !string.IsNullOrWhiteSpace(playlist.Description);

            if (_showcase is not null)
            {
                var showcaseStory = ResolvePlaylistShowcaseStory(playlist);
                var showShowcase = showcaseStory is not null && ShouldShowPlaylistShowcase(playlist);
                _showcase.IsVisible = showShowcase;
                if (showShowcase)
                {
                    _showcase.Bind(playlist, showcaseStory!);
                }
                else
                {
                    _showcase.Clear();
                }
            }

            var ranked = IsWeeklyPopularPlaylist(playlist);
            _carousel.HeightRequest = _owner.GetStoryCarouselHeight(ranked);
            if (!ReferenceEquals(_playlist, playlist) || Math.Abs(_lastWidth - _owner.Width) >= 1)
            {
                _carousel.ItemsSource = BuildReusableStoryCarouselItems(playlist, ranked);
            }

            _playlist = playlist;
            _lastWidth = _owner.Width;
        }

        private static ReusableStoryCarouselItem[] BuildReusableStoryCarouselItems(
            MobilePlaylist playlist,
            bool ranked)
        {
            var stories = playlist.Stories;
            var items = new ReusableStoryCarouselItem[stories.Count];
            for (var index = 0; index < stories.Count; index++)
            {
                items[index] = new ReusableStoryCarouselItem(
                    playlist,
                    stories[index],
                    ranked ? index + 1 : null);
            }

            return items;
        }
    }

    private static View BuildStoriesPageHeader() => new VerticalStackLayout
    {
        Spacing = 0,
        Children =
        {
            // Keep the hero fully below the persistent top action row at first render.
            new BoxView { HeightRequest = FloatingTopBarContentInset, Color = Colors.Transparent },
            BuildStoriesHero()
        }
    };

    private static View BuildStoriesHero() => new Grid
    {
        HeightRequest = StoriesHeroHeight,
        BackgroundColor = Colors.Transparent,
        Children =
        {
            new Image
            {
                Source = "stories_hero_overlay.png",
                Aspect = Aspect.AspectFit,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                InputTransparent = true
            }
        }
    };

    private View BuildFeedItemContent(LuisterFeedItem item) =>
        item.Kind switch
        {
            LuisterFeedItemKind.Loading => new ActivityIndicator
            {
                IsRunning = true,
                Color = Color.FromArgb("#0F766E"),
                Margin = new Thickness(0, 28)
            },
            LuisterFeedItemKind.Search => BuildSearchBox(),
            LuisterFeedItemKind.Account => BuildAccountPanel(),
            LuisterFeedItemKind.ContinueListening => BuildContinueListeningCard() ?? new BoxView { HeightRequest = 0 },
            LuisterFeedItemKind.Notice => BuildInlineNotice(item.Message ?? string.Empty),
            LuisterFeedItemKind.PlaylistShowcase when item.Section is not null => BuildPlaylistShowcase(item.Section),
            LuisterFeedItemKind.PlaylistShowcase => BuildPlaylistShowcase(item.Title, item.Playlists),
            LuisterFeedItemKind.PlaylistSection when item.Playlist is not null => BuildPlaylistSection(item.Playlist),
            _ => new BoxView { HeightRequest = 0 }
        };

    private View BuildPlaylistShowcase(MobileLuisterSection section) =>
        BuildPlaylistShowcase(section.Title, section.Playlists, centerHeading: IsMyStoriesSection(section));

    private void ReplaceFeedItems(IReadOnlyList<LuisterFeedItem> nextItems)
    {
#if IOS
        // Replacing the source can reset the offset to item zero. Preserve the
        // header only if the listener was still at the top before the refresh.
        var atTop = NativeFeed is { Dragging: false, Decelerating: false, Tracking: false } collection &&
            Math.Abs(collection.ContentOffset.Y + collection.AdjustedContentInset.Top) < 1;
#endif
        _feedView!.ItemsSource = new ObservableCollection<LuisterFeedItem>(nextItems);
#if IOS
        if (atTop) ShowFeedHeaderAfterLayout();
#endif
    }

    private void UpdatePersonalPlaylistRow()
    {
        if (_feedView?.ItemsSource is not ObservableCollection<LuisterFeedItem> items)
        {
            RenderPlaylistContent();
            return;
        }

        var next = BuildFeedItems();
        // Keep existing cells and horizontal scroll positions. Only a personal row or the empty
        // notice can appear/disappear here. Gratis may also move when the first playlist is created.
        static (LuisterFeedItemKind, string?) Key(LuisterFeedItem item) =>
            (item.Kind, item.Playlist?.Slug ?? item.Section?.Kind);
        var keys = next.Select(Key).ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
            if (!keys.Contains(Key(items[i]))) items.RemoveAt(i);

        for (var i = 0; i < next.Count; i++)
        {
            var item = next[i];
            if (i >= items.Count || Key(items[i]) != Key(item))
            {
                var existing = items.FirstOrDefault(current => Key(current) == Key(item));
                if (existing is null) { items.Insert(i, item); continue; }
                items.Move(items.IndexOf(existing), i);
            }
            if (item.Section is { } section && IsMyStoriesSection(section) &&
                !MobileLuisterSection.SamePersonalCards(items[i].Section, section))
                items[i] = item;
        }
    }

    private static Shadow BuildScrollContentShadow(Brush brush, Point offset, float radius, float opacity) =>
        IsAndroid
            ? null!
            : new Shadow
            {
                Brush = brush,
                Offset = offset,
                Radius = radius,
                Opacity = opacity
            };

    private static IShape? BuildArtworkShape(double cornerRadius) =>
        new RoundRectangle { CornerRadius = cornerRadius };

    private static void CacheIpadStoryCard(View card)
    {
#if IOS
        if (DeviceInfo.Current.Idiom != DeviceIdiom.Tablet)
        {
            return;
        }

        void ConfigureCache(object? sender, EventArgs args)
        {
            if (card.Handler?.PlatformView is UIKit.UIView nativeView)
            {
                // Flatten the artwork, rounded mask, badges and labels once at
                // Retina resolution. Core Animation invalidates this cache when
                // content changes; touch targets and accessibility stay native.
                // Apply only to cards, never to the live blurred navigation bars.
                nativeView.Layer.RasterizationScale = nativeView.Window?.Screen.Scale ?? UIKit.UIScreen.MainScreen.Scale;
                nativeView.Layer.ShouldRasterize = true;
            }
        }

        card.HandlerChanged += ConfigureCache;
        card.Loaded += ConfigureCache;
        ConfigureCache(null, EventArgs.Empty);
#endif
    }

    private void QueueSearchRender()
    {
        if (!_hasLoaded)
        {
            return;
        }

        _searchDebounceCancellation?.Cancel();
        _searchDebounceCancellation?.Dispose();
        _searchDebounceCancellation = new CancellationTokenSource();
        var token = _searchDebounceCancellation.Token;
        _ = DebounceSearchRenderAsync(token);
    }

    private async Task DebounceSearchRenderAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(220, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                _ = ResetScrollPositionAsync();
                RenderPlaylistContent();
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ResetScrollPositionAsync()
    {
        if (!_isPageActive)
        {
            return;
        }

        try
        {
            if (UsesCollectionViewFeed)
            {
                _feedView!.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
            }
            else
            {
                await (_activeScrollView ?? _scrollView)!.ScrollToAsync(0, 0, false);
            }

            await Task.CompletedTask;
        }
        catch
        {
        }
    }

    private View BuildLuisterTopBar()
    {
        return MobileTopBar.BuildStoriesTopBar(
            this,
            _apiClient,
            _sessionState.Current,
            notificationAction: RequestNotificationsAsync,
            notificationCount: _notificationPage?.UnreadCount ?? 0);
    }

    private Task RequestNotificationsAsync()
    {
        return Shell.Current.GoToAsync(nameof(KennisgewingsPage), animate: false);
    }

    private View BuildSearchBox()
    {
        return new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Color.FromArgb("#E6DDCA"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 22 },
            Padding = new Thickness(16, 4),
            Shadow = new Shadow
            {
                Brush = Brush.Black,
                Offset = new Point(0, 4),
                Radius = 12,
                Opacity = 0.05f
            },
            Content = _searchEntry
        };
    }

    private static Border BuildMenuCircleButton(Color lineColor, Color backgroundColor) =>
        new()
        {
            BackgroundColor = backgroundColor,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 23 },
            WidthRequest = 46,
            HeightRequest = 46,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 4,
                WidthRequest = 18,
                HeightRequest = 14,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                InputTransparent = true,
                Children =
                {
                    BuildMenuLine(lineColor),
                    BuildMenuLine(lineColor),
                    BuildMenuLine(lineColor)
                }
            }
        };

    private static BoxView BuildMenuLine(Color color) =>
        new()
        {
            Color = color,
            WidthRequest = 18,
            HeightRequest = 2,
            HorizontalOptions = LayoutOptions.Center
        };

    private static Border BuildHeaderCircleButton(string text, double fontSize, Color textColor, Color backgroundColor) =>
        new()
        {
            BackgroundColor = backgroundColor,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 23 },
            WidthRequest = 46,
            HeightRequest = 46,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label
            {
                Text = text,
                FontSize = fontSize,
                FontAttributes = FontAttributes.Bold,
                TextColor = textColor,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
                Margin = text == "⌕" ? new Thickness(0, -2, 0, 0) : Thickness.Zero,
                InputTransparent = true
            }
        };

    private Border BuildProfileButton()
    {
        var session = _sessionState.Current;
        if (string.IsNullOrWhiteSpace(session.ProfileImageUrl))
        {
            return BuildHeaderCircleButton(BuildInitials(session), 15, Color.FromArgb("#0B3534"), Color.FromArgb("#FFD45A"));
        }

        return new Border
        {
            BackgroundColor = Color.FromArgb("#F7EAD0"),
            Stroke = Colors.White,
            StrokeThickness = 2,
            StrokeShape = new RoundRectangle { CornerRadius = 23 },
            WidthRequest = 46,
            HeightRequest = 46,
            Padding = 0,
            VerticalOptions = LayoutOptions.Center,
            Content = new ProgressiveCachedImage(
                _apiClient,
                new ProgressiveImageRequest(session.ProfileImageUrl))
            {
                Aspect = Aspect.AspectFill,
                WidthRequest = 46,
                HeightRequest = 46,
                InputTransparent = true
            }
        };
    }

    private void ShowMenu()
    {
        if (_menuOverlay is null)
        {
            _menuOverlay = MobileMenuSheet.BuildOverlay(
                "Menu",
                HandleMenuChoiceAsync,
                "My stories",
                "Karakters",
                "Karakter-pare",
                "Karakter Raai",
                "Afgelaai",
                "Instellings");
            _menuOverlay.IsVisible = false;
            _menuOverlay.ZIndex = 300;
            _rootLayout.Children.Add(_menuOverlay);
        }

        _menuOverlay.IsVisible = true;
    }

    private void HideMenu()
    {
        if (_menuOverlay is not null)
        {
            _menuOverlay.IsVisible = false;
        }
    }

    private Task HandleMenuChoiceAsync(string? choice)
    {
        HideMenu();
        if (choice is null)
        {
            return Task.CompletedTask;
        }

        return _navigationGate.RunAsync(async () =>
        {
            try
            {
                switch (choice)
                {
                    case "My stories":
                        await Shell.Current.GoToAsync(nameof(MyStoriesPage), animate: true);
                        break;
                    case "Karakters":
                        await Shell.Current.GoToAsync("//Karakters", animate: false);
                        break;
                    case "Karakter-pare":
                        await Shell.Current.GoToAsync(nameof(KarakterPareConfigPage), animate: true);
                        break;
                    case "Karakter Raai":
                        await Shell.Current.GoToAsync(nameof(KarakterRaaiConfigPage), animate: true);
                        break;
                    case "Afgelaai":
                        await Shell.Current.GoToAsync(nameof(DownloadedPage), animate: true);
                        break;
                    case "Instellings":
                        await Shell.Current.GoToAsync(nameof(SettingsPage), animate: true);
                        break;
                }
            }
            catch (Exception ex)
            {
                _analytics.TrackException(ex, "mobile_menu_navigation_failed", new Dictionary<string, object>
                {
                    ["menu_choice"] = choice
                });
                await DisplayAlertAsync(
                    "Kon nie oopmaak nie",
                    "Dié blad kon nie nou oopmaak nie. Probeer asseblief weer.",
                    "Reg so");
            }
        });
    }

    private void StartKaraktersDestinationWarmup(CancellationToken cancellationToken)
    {
        if (_hasStartedKaraktersDestinationWarmup)
        {
            return;
        }

        _hasStartedKaraktersDestinationWarmup = true;
        _ = WarmKaraktersDestinationAsync(cancellationToken);
    }

    private async Task WarmKaraktersDestinationAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Let Luister finish its first frame before constructing the hidden destination.
            await Task.Delay(180, cancellationToken);

            // Shell creates this destination on demand. On iOS warm just its
            // data after the feed loads, without laying out a hidden page.
            if (IsIOS)
            {
                await _apiClient.WarmCharactersCacheAsync(cancellationToken);
                return;
            }

            KaraktersPage? karaktersPage = null;
            await MainThread.InvokeOnMainThreadAsync(() =>
                karaktersPage = _services.GetRequiredService<KaraktersPage>());

            await _apiClient.WarmCharactersCacheAsync(cancellationToken);
            if (karaktersPage is not null)
            {
                await karaktersPage.PreloadCachedContentAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // A direct tap can win the warmup race; the visible page then loads normally.
            _hasStartedKaraktersDestinationWarmup = false;
        }
        catch
        {
            // Preloading is best-effort and must never affect Luister.
            _hasStartedKaraktersDestinationWarmup = false;
        }
    }

    private async Task RefreshNotificationsInBackgroundAsync()
    {
        var cancellationToken = _pageActivityCancellation?.Token ?? default;
        if (!_sessionState.Current.IsSignedIn || _isRefreshingNotifications)
        {
            return;
        }

        _isRefreshingNotifications = true;
        try
        {
            _notificationPage = await _apiClient.GetNotificationsAsync(cancellationToken: cancellationToken);
            MainThread.BeginInvokeOnMainThread(RenderFloatingTopBar);
        }
        catch
        {
            // Notification badges are helpful, but must never block the Luister page.
        }
        finally
        {
            _isRefreshingNotifications = false;
        }
    }

    private void StartNotificationRefreshTimer()
    {
        if (_notificationRefreshTimer is not null)
        {
            _notificationRefreshTimer.Start();
            return;
        }

        _notificationRefreshTimer = Dispatcher.CreateTimer();
        _notificationRefreshTimer.Interval = NotificationBadgeRefreshInterval;
        _notificationRefreshTimer.Tick += (_, _) =>
        {
            if (_isPageActive && _sessionState.Current.IsSignedIn)
            {
                _ = RefreshNotificationsInBackgroundAsync();
            }
        };
        _notificationRefreshTimer.Start();
    }

    private void StopNotificationRefreshTimer()
    {
        _notificationRefreshTimer?.Stop();
    }

    private void StartOortjiesPeekMascot()
    {
        _recentOortjiesPeekTimes.Clear();
        ScheduleOortjiesPeek(RandomDelay(OortjiesInitialDelayMin, OortjiesInitialDelayMax));
    }

    private void StopOortjiesPeekMascot()
    {
        _oortjiesPeekTimer?.Stop();
        _oortjiesHideTimer?.Stop();
        _oortjiesPeekMascot.CancelAnimations();
        _oortjiesPeekMascot.Opacity = 0;
        _oortjiesPeekMascot.IsVisible = false;
        _oortjiesPeekMascot.InputTransparent = true;
        _isOortjiesPeekVisible = false;
        _lastOortjiesPeekSide = null;
        _activeOortjiesPeekPlacement = null;
        _recentOortjiesPeekTimes.Clear();
    }

    private void ScheduleOortjiesPeek(TimeSpan delay)
    {
        _oortjiesPeekTimer?.Stop();
        _oortjiesPeekTimer = Dispatcher.CreateTimer();
        _oortjiesPeekTimer.Interval = delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
        _oortjiesPeekTimer.Tick += (_, _) =>
        {
            _oortjiesPeekTimer?.Stop();
            ShowOortjiesPeekMascot();
        };
        _oortjiesPeekTimer.Start();
    }

    private void ScheduleOortjiesHide()
    {
        _oortjiesHideTimer?.Stop();
        _oortjiesHideTimer = Dispatcher.CreateTimer();
        _oortjiesHideTimer.Interval = OortjiesPeekVisibleDuration;
        _oortjiesHideTimer.Tick += (_, _) =>
        {
            _oortjiesHideTimer?.Stop();
            HideOortjiesPeekMascot(jump: false);
        };
        _oortjiesHideTimer.Start();
    }

    private void ShowOortjiesPeekMascot()
    {
        if (!_isPageActive || Handler is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        _recentOortjiesPeekTimes.RemoveAll(timestamp => now - timestamp >= OortjiesPeekWindow);
        if (_recentOortjiesPeekTimes.Count >= MaxOortjiesPeeksPerWindow)
        {
            var nextAllowedAt = _recentOortjiesPeekTimes[0] + OortjiesPeekWindow;
            ScheduleOortjiesPeek(nextAllowedAt - now + RandomDelay(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(24)));
            return;
        }

        var placement = BuildOortjiesPeekPlacement(ChooseOortjiesPeekSide());
        _activeOortjiesPeekPlacement = placement;
        _recentOortjiesPeekTimes.Add(now);
        _oortjiesPeekMascot.CancelAnimations();
        _oortjiesPeekMascot.WidthRequest = OortjiesPeekWidth;
        _oortjiesPeekMascot.HeightRequest = OortjiesPeekHeight;
        _oortjiesPeekMascot.Rotation = placement.Rotation;
        _oortjiesPeekMascot.TranslationX = placement.HiddenX;
        _oortjiesPeekMascot.TranslationY = placement.HiddenY;
        _oortjiesPeekMascot.Opacity = 0;
        _oortjiesPeekMascot.InputTransparent = false;
        _oortjiesPeekMascot.IsVisible = true;
        _isOortjiesPeekVisible = true;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await Task.WhenAll(
                    _oortjiesPeekMascot.TranslateToAsync(placement.VisibleX, placement.VisibleY, 740, Easing.CubicOut),
                    _oortjiesPeekMascot.FadeToAsync(1, 240, Easing.CubicOut));
            }
            catch
            {
                _oortjiesPeekMascot.TranslationX = placement.VisibleX;
                _oortjiesPeekMascot.TranslationY = placement.VisibleY;
                _oortjiesPeekMascot.Opacity = 1;
            }

            if (_isPageActive && _isOortjiesPeekVisible)
            {
                ScheduleOortjiesHide();
            }
        });
    }

    private void HideOortjiesPeekMascot(bool jump)
    {
        if (!_isOortjiesPeekVisible)
        {
            return;
        }

        _oortjiesHideTimer?.Stop();
        _isOortjiesPeekVisible = false;
        _oortjiesPeekMascot.InputTransparent = true;
        if (_activeOortjiesPeekPlacement is not { } placement)
        {
            _oortjiesPeekMascot.Opacity = 0;
            _oortjiesPeekMascot.IsVisible = false;
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                _oortjiesPeekMascot.CancelAnimations();
                var awayStart = jump
                    ? _oortjiesPeekMascot.TranslateToAsync(placement.JumpX, placement.JumpY, 180, Easing.CubicOut)
                    : _oortjiesPeekMascot.TranslateToAsync(placement.WiggleX, placement.WiggleY, 220, Easing.CubicOut);
                await awayStart;
                // Keep Oortjies opaque while he retreats so the screen edge
                // progressively hides him instead of a fade making him vanish.
                await _oortjiesPeekMascot.TranslateToAsync(
                    placement.HiddenX,
                    placement.HiddenY,
                    jump ? 360u : 520u,
                    Easing.CubicIn);
                _oortjiesPeekMascot.Opacity = 0;
            }
            catch
            {
                _oortjiesPeekMascot.TranslationX = placement.HiddenX;
                _oortjiesPeekMascot.TranslationY = placement.HiddenY;
                _oortjiesPeekMascot.Opacity = 0;
            }

            _oortjiesPeekMascot.IsVisible = false;
            _activeOortjiesPeekPlacement = null;
            if (_isPageActive)
            {
                ScheduleOortjiesPeek(RandomDelay(OortjiesNextDelayMin, OortjiesNextDelayMax));
            }
        });
    }

    private OortjiesPeekSide ChooseOortjiesPeekSide()
    {
        var sides = new[]
        {
            OortjiesPeekSide.Left,
            OortjiesPeekSide.Right,
            OortjiesPeekSide.Top,
            OortjiesPeekSide.Bottom
        };
        var candidates = sides.Where(side => side != _lastOortjiesPeekSide).ToArray();
        var side = candidates[Random.Shared.Next(candidates.Length)];
        _lastOortjiesPeekSide = side;
        return side;
    }

    private OortjiesPeekPlacement BuildOortjiesPeekPlacement(OortjiesPeekSide side)
    {
        var viewport = GetOortjiesViewportSize();
        var topClearance = FloatingTopBarContentInset + 8;
        var bottomClearance = BottomBarContentInset;
        var verticalCenter = RandomBetween(
            Math.Min(viewport.Height - bottomClearance, topClearance + OortjiesPeekHeight / 2),
            Math.Max(topClearance + OortjiesPeekHeight / 2, viewport.Height - bottomClearance));
        var horizontalCenter = RandomBetween(
            OortjiesPeekWidth * 0.7,
            Math.Max(OortjiesPeekWidth * 0.7, viewport.Width - OortjiesPeekWidth * 0.7));

        return side switch
        {
            OortjiesPeekSide.Right => new OortjiesPeekPlacement(
                HiddenX: viewport.Width + OortjiesPeekWidth * 0.08,
                HiddenY: verticalCenter - OortjiesPeekHeight / 2,
                VisibleX: viewport.Width - OortjiesPeekWidth * 0.58,
                VisibleY: verticalCenter - OortjiesPeekHeight / 2,
                WiggleX: viewport.Width - OortjiesPeekWidth * 0.66,
                WiggleY: verticalCenter - OortjiesPeekHeight * 0.515,
                JumpX: viewport.Width - OortjiesPeekWidth * 0.72,
                JumpY: verticalCenter - OortjiesPeekHeight * 0.54,
                Rotation: -90),
            OortjiesPeekSide.Top => new OortjiesPeekPlacement(
                HiddenX: horizontalCenter - OortjiesPeekWidth / 2,
                HiddenY: -OortjiesPeekHeight * 1.08,
                VisibleX: horizontalCenter - OortjiesPeekWidth / 2,
                VisibleY: -OortjiesPeekHeight * 0.42,
                WiggleX: horizontalCenter - OortjiesPeekWidth * 0.515,
                WiggleY: -OortjiesPeekHeight * 0.34,
                JumpX: horizontalCenter - OortjiesPeekWidth * 0.54,
                JumpY: -OortjiesPeekHeight * 0.28,
                Rotation: 180),
            OortjiesPeekSide.Bottom => new OortjiesPeekPlacement(
                HiddenX: horizontalCenter - OortjiesPeekWidth / 2,
                HiddenY: viewport.Height + OortjiesPeekHeight * 0.08,
                VisibleX: horizontalCenter - OortjiesPeekWidth / 2,
                VisibleY: viewport.Height - OortjiesPeekHeight * 0.58,
                WiggleX: horizontalCenter - OortjiesPeekWidth * 0.515,
                WiggleY: viewport.Height - OortjiesPeekHeight * 0.66,
                JumpX: horizontalCenter - OortjiesPeekWidth * 0.54,
                JumpY: viewport.Height - OortjiesPeekHeight * 0.72,
                Rotation: 0),
            _ => new OortjiesPeekPlacement(
                HiddenX: -OortjiesPeekWidth * 1.08,
                HiddenY: verticalCenter - OortjiesPeekHeight / 2,
                VisibleX: -OortjiesPeekWidth * 0.42,
                VisibleY: verticalCenter - OortjiesPeekHeight / 2,
                WiggleX: -OortjiesPeekWidth * 0.34,
                WiggleY: verticalCenter - OortjiesPeekHeight * 0.515,
                JumpX: -OortjiesPeekWidth * 0.28,
                JumpY: verticalCenter - OortjiesPeekHeight * 0.54,
                Rotation: 90)
        };
    }

    private (double Width, double Height) GetOortjiesViewportSize()
    {
        var width = _rootLayout.Width;
        var height = _rootLayout.Height;
        if (width > 0 && height > 0)
        {
            return (width, height);
        }

        var display = DeviceDisplay.MainDisplayInfo;
        return (display.Width / display.Density, display.Height / display.Density);
    }

    private static TimeSpan RandomDelay(TimeSpan min, TimeSpan max) =>
        TimeSpan.FromMilliseconds(RandomBetween(min.TotalMilliseconds, max.TotalMilliseconds));

    private static double RandomBetween(double min, double max)
    {
        if (max <= min)
        {
            return min;
        }

        return min + Random.Shared.NextDouble() * (max - min);
    }
    private Task OpenAccountAsync() =>
        _navigationGate.RunAsync(OpenAccountCoreAsync);

    private static Task OpenAccountCoreAsync() =>
        Shell.Current.GoToAsync(nameof(AccountPage), animate: true);

    private Task OpenProfileAsync() =>
        _navigationGate.RunAsync(() => Shell.Current.GoToAsync(nameof(ProfilePage), animate: true));

    private static string BuildInitials(MobileSession session)
    {
        var source = !string.IsNullOrWhiteSpace(session.DisplayName)
            ? session.DisplayName
            : session.Email;

        if (string.IsNullOrWhiteSpace(source))
        {
            return "S";
        }

        var localName = source.Contains('@', StringComparison.Ordinal)
            ? source[..source.IndexOf('@')]
            : source;
        var tokens = localName
            .Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(2)
            .ToArray();

        if (tokens.Length >= 2)
        {
            return $"{char.ToUpperInvariant(tokens[0][0])}{char.ToUpperInvariant(tokens[1][0])}";
        }

        if (tokens.Length == 1)
        {
            var token = tokens[0];
            return token.Length >= 2
                ? $"{char.ToUpperInvariant(token[0])}{char.ToUpperInvariant(token[1])}"
                : char.ToUpperInvariant(token[0]).ToString();
        }

        return "S";
    }

    private View BuildAccountPanel()
    {
        var accountButton = new Button
        {
            Text = "Teken in of skep ’n rekening",
            TextColor = Color.FromArgb("#146D69"),
            BackgroundColor = Colors.White,
            CornerRadius = 16,
            HorizontalOptions = LayoutOptions.Center
        };
        accountButton.Clicked += async (_, _) => await OpenAccountAsync();
        return accountButton;
    }

    private View BuildPlaylistShowcase(string title, IReadOnlyList<MobilePlaylist> playlists, bool centerHeading = false)
    {
        var section = new VerticalStackLayout { Spacing = 10 };
        MobileResponsiveLayout.ApplyCenteredContent(section, Width, 1100);
        var heading = PageHelpers.BuildSectionTitle(string.IsNullOrWhiteSpace(title) ? "Speellyste" : title);
        if (centerHeading)
            heading.HorizontalTextAlignment = TextAlignment.Center;
        section.Children.Add(heading);

        section.Children.Add(BuildHorizontalCarousel(
            playlists,
            centerHeading ? MobileResponsiveLayout.ResolvePlaylistCarouselCardWidth(Width, IsAndroid) + 70 : GetPlaylistCarouselHeight(),
            playlist => BuildPlaylistCard(playlist)));

        return section;
    }

    private View BuildPlaylistCard(MobilePlaylist playlist)
    {
        var cardWidth = MobileResponsiveLayout.ResolvePlaylistCarouselCardWidth(Width, IsAndroid);
        var isPersonal = playlist.PersonalPlaylistId.HasValue;
        var artworkHeight = isPersonal ? cardWidth : cardWidth / PlaylistCarouselImageAspectRatio;
        var card = new Border
        {
            WidthRequest = cardWidth,
            BackgroundColor = Colors.Transparent,
            StrokeThickness = 0,
            Padding = 0,
            Content = new VerticalStackLayout
            {
                Spacing = 9,
                Children =
                {
                    new Border
                    {
                        StrokeThickness = isPersonal ? 1 : 0,
                        Stroke = isPersonal ? new SolidColorBrush(Color.FromRgba(40, 70, 78, 31)) : null,
                        BackgroundColor = isPersonal ? Colors.White.WithAlpha(0.16f) : Colors.Transparent,
                        Padding = isPersonal ? 8 : 0,
                        StrokeShape = BuildArtworkShape(isPersonal ? 21 : 16),
                        HeightRequest = artworkHeight,
                        Content = BuildPlaylistArtwork(playlist)
                    },
                    new Label
                    {
                        Text = playlist.Title,
                        FontSize = 17,
                        HorizontalTextAlignment = playlist.PersonalPlaylistId.HasValue ? TextAlignment.Center : TextAlignment.Start,
                        TextColor = Color.FromArgb("#1B2231"),
                        TextDecorations = TextDecorations.Underline,
                        MaxLines = 2,
                        LineBreakMode = LineBreakMode.TailTruncation,
                        LineHeight = 1.15
                    }
                }
            }
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenPlaylistAsync(playlist);
        card.GestureRecognizers.Add(tap);
        return card;
    }

    private View BuildPlaylistArtwork(MobilePlaylist playlist)
    {
        if (playlist.PersonalPlaylistId.HasValue && playlist.CoverUrls is { Count: > 1 } covers)
        {
            var grid = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) },
                RowDefinitions = { new(GridLength.Star), new(GridLength.Star) },
                ColumnSpacing = 6,
                RowSpacing = 6
            };
            for (var i = 0; i < 4; i++)
            {
                var tile = new Border
                {
                    StrokeThickness = 0,
                    StrokeShape = BuildArtworkShape(12),
                    BackgroundColor = Color.FromArgb("#487674"),
                    Padding = 0
                };
                if (i < covers.Count)
                {
                    tile.Content = new ProgressiveCachedImage(_apiClient, new ProgressiveImageRequest(covers[i]))
                    {
                        PrepareForScrolling = true,
                        Aspect = Aspect.AspectFill
                    };
                }
                grid.Add(tile, i % 2, i / 2);
            }
            return grid;
        }

        var image = new ProgressiveCachedImage(_apiClient,
            new ProgressiveImageRequest(playlist.ArtworkUrl, FallbackFile: "schink_background.jpeg"))
        {
            PrepareForScrolling = true,
            Aspect = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        return playlist.PersonalPlaylistId.HasValue
            ? new Border { StrokeShape = BuildArtworkShape(12), StrokeThickness = 0, Padding = 0, Content = image }
            : image;
    }

    private View BuildPlaylistTitleLink(MobilePlaylist? playlist = null)
    {
        var heading = new Grid
        {
            BindingContext = playlist,
            MinimumHeightRequest = 48,
            HorizontalOptions = LayoutOptions.Center,
            ColumnSpacing = 10,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(34) }
        };
        var title = new Label
        {
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#222222"),
            InputTransparent = true,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };
        title.SetBinding(Label.TextProperty, static (MobilePlaylist item) => item.Title);
        var arrow = new Border
        {
            WidthRequest = 34,
            HeightRequest = 34,
            VerticalOptions = LayoutOptions.Center,
            BackgroundColor = Color.FromArgb("#FFD45A"),
            StrokeShape = new Ellipse(),
            StrokeThickness = 0,
            Padding = 0,
            InputTransparent = true,
            Content = new Label
            {
                Text = "\uf061",
                FontFamily = MobileFavoriteHeart.ResolveFontFamily(true),
                FontSize = 18,
                FontAutoScalingEnabled = false,
                TextColor = Color.FromArgb("#102D2E"),
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            }
        };
        heading.Add(title);
        heading.Add(arrow, 1);
        AutomationProperties.SetIsInAccessibleTree(title, false);
        AutomationProperties.SetExcludedWithChildren(arrow, true);
        heading.SetBinding(SemanticProperties.DescriptionProperty, static (MobilePlaylist item) => item.Title);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level2);
        SemanticProperties.SetHint(heading, "Maak die speellys oop");
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (heading.BindingContext is MobilePlaylist current)
                await OpenPlaylistAsync(current);
        };
        heading.GestureRecognizers.Add(tap);
        arrow.Loaded += (_, _) =>
        {
            _playlistArrows.Add(arrow);
            StartPlaylistPulse();
        };
        arrow.Unloaded += (_, _) =>
        {
            _playlistArrows.Remove(arrow);
            arrow.Scale = 1;
            if (_playlistArrows.Count == 0) StopPlaylistPulse();
        };
        return heading;
    }

    private void StartPlaylistPulse()
    {
        if (!_isPageActive || _playlistArrows.Count == 0 || this.AnimationIsRunning(PlaylistPulse) ||
            CharacterAnimations.ReduceMotion) return;

        // One shared pulse for the loaded rows, with two seconds at rest between pulses.
        void SetScale(double scale)
        {
            foreach (var arrow in _playlistArrows) arrow.Scale = scale;
        }

        var pulse = new Animation
        {
            { 0, 0.25, new Animation(SetScale, 1, 1.05, Easing.SinInOut) },
            { 0.25, 0.5, new Animation(SetScale, 1.05, 1, Easing.SinInOut) }
        };
        pulse.Commit(this, PlaylistPulse, rate: 33, length: 4000,
            repeat: () => _isPageActive && _playlistArrows.Count > 0 && !CharacterAnimations.ReduceMotion);
    }

    private void StopPlaylistPulse()
    {
        this.AbortAnimation(PlaylistPulse);
        foreach (var arrow in _playlistArrows) arrow.Scale = 1;
    }

    private View BuildPlaylistSection(MobilePlaylist playlist)
    {
        var section = new VerticalStackLayout { Spacing = 10 };
        MobileResponsiveLayout.ApplyCenteredContent(section, Width, 1100);
        section.Children.Add(BuildPlaylistTitleLink(playlist));

        if (!string.IsNullOrWhiteSpace(playlist.Description))
        {
            section.Children.Add(new Label
            {
                Text = playlist.Description,
                FontSize = 14,
                TextColor = Color.FromArgb("#5F5F5F"),
                HorizontalOptions = LayoutOptions.Fill,
                HorizontalTextAlignment = TextAlignment.Center
            });
        }

        var showcaseStory = ResolvePlaylistShowcaseStory(playlist);
        if (showcaseStory is not null && ShouldShowPlaylistShowcase(playlist))
        {
            section.Children.Add(BuildPlaylistShowcaseStory(playlist, showcaseStory));
        }

        section.Children.Add(IsWeeklyPopularPlaylist(playlist)
            ? BuildRankedStoryCarousel(playlist)
            : BuildHorizontalCarousel(
                playlist.Stories,
                GetStoryCarouselHeight(),
                story => BuildLuisterStoryCarouselCard(playlist, story)));

        return section;
    }

    private View BuildPlaylistShowcaseStory(MobilePlaylist playlist, MobileStorySummary story)
    {
        var wideLayout = MobileResponsiveLayout.IsWide(Width);
        var pageWidth = MobileResponsiveLayout.ResolveWidth(Width);
        var coverWidth = ResolvePlaylistShowcaseCoverWidth(wideLayout, pageWidth);
        var coverHeight = ResolvePlaylistShowcaseCoverHeight(wideLayout, pageWidth);
        var image = new ProgressiveCachedImage(
            _apiClient,
            PageHelpers.BuildStoryImageRequest(story, _apiClient, "schink_background.jpeg"))
        {
            PrepareForScrolling = true,
            Aspect = Aspect.AspectFill,
            WidthRequest = coverWidth,
            HeightRequest = coverHeight,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            InputTransparent = false,
            ZIndex = 0
        };
        var title = new Label
        {
            Text = string.IsNullOrWhiteSpace(story.Title) ? playlist.Title : story.Title,
            FontSize = 17,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#1B2231"),
            HorizontalTextAlignment = TextAlignment.Center,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation,
            LineHeight = 1.2
        };
        var openStoryTap = new TapGestureRecognizer();
        openStoryTap.Tapped += async (_, _) => await OpenPlaylistStoryAsync(story, playlist);
        image.GestureRecognizers.Add(openStoryTap);
        var openStoryFromTitleTap = new TapGestureRecognizer();
        openStoryFromTitleTap.Tapped += async (_, _) => await OpenPlaylistStoryAsync(story, playlist);
        title.GestureRecognizers.Add(openStoryFromTitleTap);
        var cover = new Border
        {
            Stroke = Color.FromArgb("#AA0F766E"),
            StrokeThickness = 3,
            StrokeShape = BuildArtworkShape(16),
            HeightRequest = coverHeight,
            Shadow = BuildScrollContentShadow(Brush.Black, new Point(0, 12), 26, 0.22f),
            Content = new Grid
            {
                Children =
                {
                    image,
                    BuildFavoriteOverlay(story),
                    new PlaylistAddButton(this, _apiClient, _sessionState, story)
                }
            }
        };
        if (wideLayout)
        {
            cover.WidthRequest = coverWidth;
            cover.HorizontalOptions = LayoutOptions.Center;
        }

        var showcase = new VerticalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 6),
            Children =
            {
                cover,
                title
            }
        };
        MobileResponsiveLayout.ApplyCenteredContent(showcase, Width, wideLayout ? 720 : 1100);
        return showcase;
    }

    private static double ResolvePlaylistShowcaseCoverHeight(bool wideLayout, double pageWidth)
    {
        var coverWidth = ResolvePlaylistShowcaseCoverWidth(wideLayout, pageWidth);
        var minimumHeight = wideLayout ? 360 : IsAndroid ? 220 : 248;
        var maximumHeight = wideLayout ? 540 : IsAndroid ? 308 : 360;
        return Math.Clamp(coverWidth, minimumHeight, maximumHeight);
    }

    private static double ResolvePlaylistShowcaseCoverWidth(bool wideLayout, double pageWidth) =>
        wideLayout
            ? Math.Min(640, pageWidth - 48)
            : Math.Max(320, pageWidth - (PageHorizontalPadding * 2));

    private static MobileStorySummary? ResolvePlaylistShowcaseStory(MobilePlaylist playlist) =>
        playlist.ShowcaseStory ?? playlist.Stories.FirstOrDefault();

    private static bool ShouldShowPlaylistShowcase(MobilePlaylist playlist) =>
        playlist.ShowShowcaseImageOnLuisterPage == true;

    private static bool IsWeeklyPopularPlaylist(MobilePlaylist playlist) =>
        string.Equals(playlist.Slug, "popular-stories-this-week", StringComparison.OrdinalIgnoreCase);

    private View BuildRankedStoryCarousel(MobilePlaylist playlist)
    {
        var rankedStories = playlist.Stories
            .Select((story, index) => new RankedLuisterStory(story, index + 1))
            .ToArray();

        return BuildHorizontalCarousel(
            rankedStories,
            GetStoryCarouselHeight(isRanked: true),
            rankedStory => BuildLuisterStoryCarouselCard(playlist, rankedStory.Story, rankedStory.Rank));
    }

    private double GetStoryCarouselCardWidth() =>
        MobileResponsiveLayout.ResolveStoryCarouselCardWidth(Width, IsAndroid);

    private double GetStoryCarouselCoverHeight() => StoryCover.HeightForWidth(GetStoryCarouselCardWidth());

    private double GetStoryCarouselHeight(bool isRanked = false)
    {
        var coverHeight = GetStoryCarouselCoverHeight();
        return coverHeight + (isRanked ? 84 : 70);
    }

    private double GetPlaylistCarouselHeight()
    {
        if (!MobileResponsiveLayout.IsWide(Width))
        {
            return IsAndroid ? 172 : 186;
        }

        var cardWidth = MobileResponsiveLayout.ResolvePlaylistCarouselCardWidth(Width, IsAndroid);
        var artworkHeight = cardWidth / PlaylistCarouselImageAspectRatio;
        return artworkHeight + 70;
    }

    private static CollectionView BuildHorizontalCarousel<T>(
        IReadOnlyList<T> items,
        double heightRequest,
        Func<T, View> buildItem)
    {
        var carousel = new LuisterCarouselView
        {
            AutomationId = "luister-carousel",
            EdgeInset = PageHorizontalPadding,
            ItemsSource = items,
            HeightRequest = heightRequest,
            Margin = new Thickness(-PageHorizontalPadding, 0),
            Header = BuildCarouselEdgeSpacer(),
            Footer = BuildCarouselEdgeSpacer(),
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Horizontal)
            {
                ItemSpacing = CarouselItemSpacing,
                SnapPointsType = SnapPointsType.None
            },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem,
            SelectionMode = SelectionMode.None,
            ItemTemplate = new DataTemplate(() =>
                new CarouselItemView<T>(buildItem))
        };

        return carousel;
    }

    private sealed class ReusablePlaylistShowcaseView : ContentView, IFavoriteStateTarget
    {
        private readonly LuisterPage _owner;
        private readonly ProgressiveCachedImage _image;
        private readonly Label _title;
        private readonly Button _favoriteButton;
        private readonly PlaylistAddButton _playlistButton;
        private readonly Border _cover;
        private readonly VerticalStackLayout _showcase;
        private MobilePlaylist? _playlist;
        private MobileStorySummary? _story;
        private string? _imageKey;

        public ReusablePlaylistShowcaseView(LuisterPage owner)
        {
            _owner = owner;
            _owner.RegisterFavoriteStateTarget(this);
            _image = new ProgressiveCachedImage(owner._apiClient)
            {
                PrepareForScrolling = true,
                Aspect = Aspect.AspectFill,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                InputTransparent = false,
                ZIndex = 0
            };
            _title = new Label
            {
                FontSize = 17,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#1B2231"),
                HorizontalTextAlignment = TextAlignment.Center,
                MaxLines = 2,
                LineBreakMode = LineBreakMode.TailTruncation,
                LineHeight = 1.2
            };
            _playlistButton = new PlaylistAddButton(owner, owner._apiClient, owner._sessionState);
            _favoriteButton = MobileFavoriteHeart.CreateButton(false, 25);
            ConfigureFavoriteOverlayTarget(_favoriteButton);
            _favoriteButton.AutomationId = "favorite-playlist-showcase";
            _favoriteButton.Clicked += async (_, _) =>
            {
                if (_story is not null)
                {
                    await _owner.ToggleFavoriteAsync(_story);
                }
            };

            var openStoryTap = new TapGestureRecognizer();
            openStoryTap.Tapped += async (_, _) => await OpenCurrentStoryAsync();
            _image.GestureRecognizers.Add(openStoryTap);
            var openStoryFromTitleTap = new TapGestureRecognizer();
            openStoryFromTitleTap.Tapped += async (_, _) => await OpenCurrentStoryAsync();
            _title.GestureRecognizers.Add(openStoryFromTitleTap);

            _cover = new Border
            {
                Stroke = Color.FromArgb("#AA0F766E"),
                StrokeThickness = 3,
                StrokeShape = BuildArtworkShape(16),
                Shadow = BuildScrollContentShadow(Brush.Black, new Point(0, 12), 26, 0.22f),
                Content = new Grid
                {
                    Children =
                    {
                        _image,
                        _favoriteButton,
                        _playlistButton
                    }
                }
            };
            _showcase = new VerticalStackLayout
            {
                Spacing = 8,
                Margin = new Thickness(0, 2, 0, 6),
                Children =
                {
                    _cover,
                    _title
                }
            };
            Content = _showcase;
            CacheIpadStoryCard(_showcase);
        }

        public void Bind(MobilePlaylist playlist, MobileStorySummary story)
        {
            _playlist = playlist;
            _story = _owner.ResolveCurrentFavoriteState(story);
            _playlistButton.Bind(_story);
            var wideLayout = MobileResponsiveLayout.IsWide(_owner.Width);
            var pageWidth = MobileResponsiveLayout.ResolveWidth(_owner.Width);
            var coverWidth = ResolvePlaylistShowcaseCoverWidth(wideLayout, pageWidth);
            var coverHeight = ResolvePlaylistShowcaseCoverHeight(wideLayout, pageWidth);
            _image.WidthRequest = coverWidth;
            _image.HeightRequest = coverHeight;
            _cover.HeightRequest = coverHeight;
            if (wideLayout)
            {
                _cover.WidthRequest = coverWidth;
                _cover.HorizontalOptions = LayoutOptions.Center;
            }
            else
            {
                _cover.WidthRequest = -1;
                _cover.HorizontalOptions = LayoutOptions.Fill;
            }

            MobileResponsiveLayout.ApplyCenteredContent(_showcase, _owner.Width, wideLayout ? 720 : 1100);

            var imageKey = $"{story.ImageUrl}|{story.ThumbnailUrl}";
            if (!string.Equals(_imageKey, imageKey, StringComparison.Ordinal))
            {
                _image.Request = PageHelpers.BuildStoryImageRequest(
                    story,
                    _owner._apiClient,
                    "schink_background.jpeg");
                _imageKey = imageKey;
            }

            _title.Text = string.IsNullOrWhiteSpace(story.Title) ? playlist.Title : story.Title;
            if (_story is not null)
            {
                ApplyFavoriteOverlayState(_favoriteButton, _story, updateAutomationId: false);
            }
        }

        public void Clear()
        {
            _playlist = null;
            _story = null;
            _playlistButton.Bind(null);
            _imageKey = null;
            _image.Request = null;
        }

        public void UpdateFavoriteState(string slug, bool isFavorite)
        {
            if (_story is null || !string.Equals(_story.Slug, slug, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _story = _story with { IsFavorite = isFavorite };
            ApplyFavoriteOverlayState(_favoriteButton, _story, updateAutomationId: false);
        }

        private async Task OpenCurrentStoryAsync()
        {
            if (_story is not null && _playlist is not null)
            {
                await _owner.OpenPlaylistStoryAsync(_story, _playlist);
            }
        }
    }

    private sealed class ReusableStoryCarouselCardView : ContentView, IFavoriteStateTarget, IDownloadStateTarget
    {
        private readonly LuisterPage _owner;
        private readonly ProgressiveCachedImage _artwork;
        private readonly Label _title;
        private readonly Button _favoriteButton;
        private readonly PlaylistAddButton _playlistButton;
        private readonly Button _downloadButton;
        private readonly StoryCover _cover;
        private readonly Label _rankBadge;
        private readonly View _card;
        private MobilePlaylist? _playlist;
        private MobileStorySummary? _story;
        private string? _imageKey;

        public ReusableStoryCarouselCardView(LuisterPage owner)
        {
            _owner = owner;
            _owner.RegisterFavoriteStateTarget(this);
            _owner.RegisterDownloadStateTarget(this);
            _cover = new StoryCover(owner._apiClient);
            _artwork = _cover.Artwork;
            _title = new Label
            {
                FontSize = 16,
                TextColor = Color.FromArgb("#1B2231"),
                InputTransparent = false,
                MaxLines = 2,
                LineBreakMode = LineBreakMode.TailTruncation,
                LineHeight = 1.16
            };
            _playlistButton = new PlaylistAddButton(owner, owner._apiClient, owner._sessionState);
            _favoriteButton = MobileFavoriteHeart.CreateButton(false, 25);
            ConfigureFavoriteOverlayTarget(_favoriteButton);
            _favoriteButton.AutomationId = "favorite-carousel-story";
            _favoriteButton.Clicked += async (_, _) =>
            {
                if (_story is not null)
                {
                    await _owner.ToggleFavoriteAsync(_story);
                }
            };
            _downloadButton = CreateDownloadOverlayButton();
            _downloadButton.AutomationId = "download-carousel-story";
            _downloadButton.Clicked += async (_, _) =>
            {
                if (_story is not null)
                {
                    await _owner.DownloadStoryAsync(_story, _downloadButton);
                }
            };

            var openStoryTap = new TapGestureRecognizer();
            openStoryTap.Tapped += async (_, _) => await OpenCurrentStoryAsync();
            _artwork.GestureRecognizers.Add(openStoryTap);
            var openStoryFromTitleTap = new TapGestureRecognizer();
            openStoryFromTitleTap.Tapped += async (_, _) => await OpenCurrentStoryAsync();
            _title.GestureRecognizers.Add(openStoryFromTitleTap);

            _cover.AddOverlay(_favoriteButton);
            _cover.AddOverlay(_downloadButton);
            _cover.AddOverlay(_playlistButton);
            _rankBadge = (Label)BuildStoryRankBadge(1);
            _rankBadge.IsVisible = false;
            var cardShell = new Grid
            {
                Children =
                {
                    new VerticalStackLayout
                    {
                        Spacing = 9,
                        Children =
                        {
                            _cover,
                            _title
                        }
                    },
                    _rankBadge
                }
            };
            // The iOS grid already hosts the badge and rounded cover.
            // Avoid another native border and measure pass per carousel cell.
            _card = IsIOS ? cardShell : new Border
            {
                BackgroundColor = Colors.Transparent,
                StrokeThickness = 0,
                Padding = 0,
                Content = cardShell
            };
            _card.Margin = new Thickness(0, 0, 0, 10);
            if (IsIOS) _card.BindingContext = null;
            Content = _card;
            CacheIpadStoryCard(_card);
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not ReusableStoryCarouselItem item)
            {
                _playlist = null;
                _story = null;
                _playlistButton.Bind(null);
                _imageKey = null;
                _artwork.Request = null;
                ApplyDownloadOverlayState(_downloadButton, OfflineDownloadState.NotDownloaded, null);
                IsVisible = false;
                return;
            }

            IsVisible = true;
            _playlist = item.Playlist;
            _story = _owner.ResolveCurrentFavoriteState(item.Story);
            _playlistButton.Bind(_story);
            var cardWidth = _owner.GetStoryCarouselCardWidth();
            var coverHeight = _owner.GetStoryCarouselCoverHeight();
            _artwork.WidthRequest = cardWidth;
            _artwork.HeightRequest = coverHeight;
            _cover.HeightRequest = coverHeight;
            _card.WidthRequest = cardWidth;

            var imageKey = $"{item.Story.ImageUrl}|{item.Story.ThumbnailUrl}";
            if (!string.Equals(_imageKey, imageKey, StringComparison.Ordinal))
            {
                _artwork.Request = PageHelpers.BuildStoryCardImageRequest(
                    item.Story,
                    _owner._apiClient,
                    "schink_background.jpeg");
                _imageKey = imageKey;
            }

            _title.Text = item.Story.Title;
            if (_story is not null)
            {
                ApplyFavoriteOverlayState(_favoriteButton, _story, updateAutomationId: false);
                RefreshDownloadState();
            }
            var ranked = item.Rank is not null;
            _rankBadge.IsVisible = ranked;
            _rankBadge.Text = item.Rank?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _cover.Margin = ranked ? new Thickness(0, 13, 0, 0) : Thickness.Zero;
        }

        public void UpdateFavoriteState(string slug, bool isFavorite)
        {
            if (_story is null || !string.Equals(_story.Slug, slug, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _story = _story with { IsFavorite = isFavorite };
            ApplyFavoriteOverlayState(_favoriteButton, _story, updateAutomationId: false);
        }

        public void RefreshDownloadState()
        {
            if (_story is null)
            {
                ApplyDownloadOverlayState(_downloadButton, OfflineDownloadState.NotDownloaded, null);
                return;
            }

            ApplyDownloadOverlayState(
                _downloadButton,
                _owner.ResolveDownloadState(_story),
                _story);
        }

        private async Task OpenCurrentStoryAsync()
        {
            if (_story is not null && _playlist is not null)
            {
                await _owner.OpenPlaylistStoryAsync(_story, _playlist);
            }
        }
    }

    private sealed class CarouselItemView<T>(Func<T, View> buildItem) : ContentView
    {
        private T? _renderedItem;

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not T item)
            {
                _renderedItem = default;
                Content = null;
                return;
            }

            if (EqualityComparer<T>.Default.Equals(_renderedItem, item))
            {
                return;
            }

            _renderedItem = item;
            Content = buildItem(item);
        }
    }

    private View BuildLuisterStoryCarouselCard(MobilePlaylist playlist, MobileStorySummary story, int? rank = null)
    {
        var isRanked = rank is not null;
        var cardWidth = GetStoryCarouselCardWidth();
        var coverHeight = GetStoryCarouselCoverHeight();
        var cover = new StoryCover(_apiClient)
        {
            WidthRequest = cardWidth,
            HeightRequest = coverHeight,
            Margin = isRanked ? new Thickness(0, 13, 0, 0) : Thickness.Zero
        };
        var artwork = cover.Artwork;
        artwork.Request = PageHelpers.BuildStoryCardImageRequest(story, _apiClient);
        var openStoryTap = new TapGestureRecognizer();
        openStoryTap.Tapped += async (_, _) => await OpenPlaylistStoryAsync(story, playlist);
        artwork.GestureRecognizers.Add(openStoryTap);
        var title = new Label
        {
            Text = story.Title,
            FontSize = 16,
            TextColor = Color.FromArgb("#1B2231"),
            InputTransparent = false,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation,
            LineHeight = 1.16
        };
        var openStoryFromTitleTap = new TapGestureRecognizer();
        openStoryFromTitleTap.Tapped += async (_, _) => await OpenPlaylistStoryAsync(story, playlist);
        title.GestureRecognizers.Add(openStoryFromTitleTap);
        cover.AddOverlay(BuildFavoriteOverlay(story));
        cover.AddOverlay(BuildDownloadOverlay(story));
        cover.AddOverlay(new PlaylistAddButton(this, _apiClient, _sessionState, story));

        var cardShell = new Grid
        {
            Children =
            {
                new VerticalStackLayout
                {
                    Spacing = 9,
                    Children =
                    {
                        cover,
                        title
                    }
                }
            }
        };
        if (rank is not null)
        {
            cardShell.Children.Add(BuildStoryRankBadge(rank.Value));
        }

        var card = new Border
        {
            WidthRequest = cardWidth,
            BackgroundColor = Colors.Transparent,
            StrokeThickness = 0,
            Padding = 0,
            Margin = new Thickness(0, 0, 0, 10),
            Content = cardShell
        };
        return card;
    }

    private static View BuildStoryRankBadge(int rank)
    {
        var badge = new Label
        {
            Text = rank.ToString(CultureInfo.InvariantCulture),
            TextColor = Color.FromArgb("#FFFEF8"),
            FontFamily = "Arial Rounded MT Bold",
            FontSize = 76,
            FontAttributes = FontAttributes.Bold,
            LineHeight = 0.82,
            // Reusable carousel cards are initially created with rank 1. Reserve
            // enough width up front so rank 10 is not clipped to its first digit.
            MinimumWidthRequest = 112,
            Margin = new Thickness(0, -1, 0, 0),
            TranslationY = IsAndroid ? -13 : 0,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            InputTransparent = true,
            ZIndex = 6,
            Shadow = BuildScrollContentShadow(new SolidColorBrush(Color.FromArgb("#344146")), new Point(0, 6), 12, 0.24f)
        };

#if ANDROID
        badge.HandlerChanged += (_, _) =>
        {
            if (badge.Handler?.PlatformView is Android.Widget.TextView nativeLabel)
            {
                nativeLabel.SetIncludeFontPadding(false);
            }
        };
#endif

        return badge;
    }

    private View BuildFavoriteOverlay(MobileStorySummary story)
    {
        var target = MobileFavoriteHeart.CreateButton(story.IsFavorite, 25);
        ConfigureFavoriteOverlayTarget(target);
        ApplyFavoriteOverlayState(target, story);
        target.Clicked += async (_, _) => await ToggleFavoriteAsync(story);
        return target;
    }

    private static void ConfigureFavoriteOverlayTarget(Button target)
    {
        target.WidthRequest = 44;
        target.HeightRequest = 44;
        target.Margin = new Thickness(0, 6, 6, 0);
        target.HorizontalOptions = LayoutOptions.End;
        target.VerticalOptions = LayoutOptions.Start;
        target.ZIndex = 20;
    }

    private static void ApplyFavoriteOverlayState(
        Button target,
        MobileStorySummary story,
        bool updateAutomationId = true)
    {
        MobileFavoriteHeart.UpdateButton(target, story.IsFavorite);
        target.Shadow = BuildScrollContentShadow(
            Brush.Black,
            new Point(0, 2),
            7,
            story.IsFavorite ? 0.28f : 0.95f);
        if (updateAutomationId)
        {
            target.AutomationId = $"favorite-{story.Slug}";
        }
        SemanticProperties.SetDescription(
            target,
            story.IsFavorite ? "Verwyder gunsteling" : "Voeg by gunsteling");
    }

    private View BuildDownloadOverlay(MobileStorySummary story)
    {
        var target = CreateDownloadOverlayButton();
        ApplyDownloadOverlayState(target, ResolveDownloadState(story), story);
        target.Clicked += async (_, _) => await DownloadStoryAsync(story, target);
        return target;
    }

    private static Button CreateDownloadOverlayButton() =>
        new()
        {
            Text = DownloadGlyph,
            FontFamily = MobileFavoriteHeart.ResolveFontFamily(true),
            FontAttributes = FontAttributes.None,
            FontSize = 23,
            TextColor = Color.FromArgb("#E6FFFFFF"),
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            Padding = 0,
            WidthRequest = 44,
            HeightRequest = 44,
            Margin = new Thickness(6, 0, 0, 6),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.End,
            ZIndex = 20
        };

    private static void ApplyDownloadOverlayState(
        Button target,
        OfflineDownloadState state,
        MobileStorySummary? story)
    {
        var isDownloaded = state == OfflineDownloadState.Downloaded;
        var isDownloading = state == OfflineDownloadState.Downloading;
        target.Text = isDownloaded ? DownloadedGlyph : DownloadGlyph;
        target.FontFamily = MobileFavoriteHeart.ResolveFontFamily(true);
        target.TextColor = isDownloaded
            ? Color.FromArgb("#D6FFE6")
            : Color.FromArgb("#E6FFFFFF");
        target.IsEnabled = !isDownloading;
        target.Opacity = isDownloading ? 0.58 : 1;
        target.Shadow = BuildScrollContentShadow(
            Brush.Black,
            new Point(0, 2),
            7,
            isDownloaded ? 0.28f : 0.95f);
        if (story is not null && string.IsNullOrWhiteSpace(target.AutomationId))
        {
            target.AutomationId = $"download-{story.Slug}";
        }

        SemanticProperties.SetDescription(
            target,
            state switch
            {
                OfflineDownloadState.Downloading => "Storie word afgelaai",
                OfflineDownloadState.Downloaded => "Reeds afgelaai vir offline luister",
                _ => "Laai af vir offline luister"
            });
    }

    private View? BuildContinueListeningCard()
    {
        var item = _continueListeningState.Current;
        if (item is null)
        {
            return null;
        }

        var resolvedStory = ResolveContinueListeningStory(item);
        var story = resolvedStory?.Story ?? ToMobileStorySummary(item);
        var playlistTitle = resolvedStory?.Playlist?.Title ?? item.PlaylistTitle;
        var progress = CalculateContinueProgress(item.PositionSeconds, story.DurationSeconds ?? item.DurationSeconds);

        var artwork = new Border
        {
            WidthRequest = 82,
            HeightRequest = 82,
            StrokeThickness = 0,
            StrokeShape = BuildArtworkShape(14),
            Content = new ProgressiveCachedImage(
                _apiClient,
                PageHelpers.BuildStoryCardImageRequest(story, _apiClient, "schink_background.jpeg"))
            {
                PrepareForScrolling = true,
                Aspect = Aspect.AspectFill
            }
        };

        var playButton = new Border
        {
            AutomationId = "continue-listening-play",
            WidthRequest = 48,
            HeightRequest = 48,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 999 },
            BackgroundColor = Color.FromArgb("#F4C044"),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label
            {
                Text = "▶",
                Margin = new Thickness(3, 0, 0, 0),
                FontSize = 21,
                TextColor = Color.FromArgb("#26302F"),
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            }
        };
        SemanticProperties.SetDescription(playButton, $"Speel {story.Title}");

        var playTap = new TapGestureRecognizer();
        playTap.Tapped += async (_, _) => await StartContinueListeningAsync(item);
        playButton.GestureRecognizers.Add(playTap);

        var details = new VerticalStackLayout
        {
            Spacing = 5,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = story.Title,
                    FontSize = 17,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Color.FromArgb("#1B2231"),
                    MaxLines = 2,
                    LineBreakMode = LineBreakMode.TailTruncation
                },
                new Label
                {
                    Text = string.IsNullOrWhiteSpace(playlistTitle)
                        ? "Gaan voort waar jy laas geluister het"
                        : playlistTitle,
                    FontSize = 13,
                    TextColor = Color.FromArgb("#686F6D"),
                    MaxLines = 1,
                    LineBreakMode = LineBreakMode.TailTruncation
                },
                new ProgressBar
                {
                    Progress = progress,
                    ProgressColor = Color.FromArgb("#0F766E"),
                    BackgroundColor = Color.FromArgb("#E5DDC8"),
                    HeightRequest = 4
                },
                new Label
                {
                    Text = BuildContinueTimeText(item.PositionSeconds, story.DurationSeconds ?? item.DurationSeconds),
                    FontSize = 12,
                    TextColor = Color.FromArgb("#767B78")
                }
            }
        };

        var openStorySurface = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = 94 },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 8,
            Children =
            {
                artwork,
                details
            }
        };
        Grid.SetColumn(artwork, 0);
        Grid.SetColumn(details, 1);

        var cardTap = new TapGestureRecognizer();
        cardTap.Tapped += async (_, _) => await OpenContinueListeningAsync(item);
        openStorySurface.GestureRecognizers.Add(cardTap);
        SemanticProperties.SetDescription(openStorySurface, $"Maak {story.Title} oop");

        var cardGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = 54 }
            },
            ColumnSpacing = 8,
            Children =
            {
                openStorySurface,
                playButton
            }
        };
        Grid.SetColumn(playButton, 1);

        var card = new Border
        {
            BackgroundColor = Color.FromArgb("#FBF7EC"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            Padding = 12,
            Shadow = BuildScrollContentShadow(Brush.Black, new Point(0, 8), 18, 0.12f),
            Content = cardGrid
        };

        var clearButton = new Button
        {
            Text = "×",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#0F766E"),
            BackgroundColor = Colors.Transparent,
            Padding = 0,
            WidthRequest = 34,
            HeightRequest = 34,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };
        clearButton.AutomationId = "continue-listening-clear";
        SemanticProperties.SetDescription(clearButton, "Maak skoon");
        clearButton.Clicked += (_, _) => ClearContinueListening();

        var heading = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            Children =
            {
                new Label
                {
                    Text = "Gaan voort met luister",
                    FontSize = 22,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Color.FromArgb("#1B2231"),
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center
                },
                clearButton
            }
        };
        Grid.SetColumn(clearButton, 1);

        var section = new VerticalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                heading,
                card
            }
        };
        MobileResponsiveLayout.ApplyCenteredContent(section, Width, 820);
        return section;
    }

    private void ClearContinueListening()
    {
        _continueListeningState.Clear();
        RenderPlaylistContent();
    }

    private (MobileStorySummary Story, MobilePlaylist? Playlist)? ResolveContinueListeningStory(ContinueListeningItem item)
    {
        foreach (var playlist in EnumerateLuisterPlaylists())
        {
            if (item.PlaylistSlug is not null &&
                !string.Equals(item.PlaylistSlug, playlist.Slug, StringComparison.OrdinalIgnoreCase))
                continue;
            var story = playlist.Stories.FirstOrDefault(candidate => StoryMatchesContinueItem(candidate, item));
            if (story is not null)
            {
                return (story, item.PlaylistSlug is null ? null : playlist);
            }

            if (playlist.ShowcaseStory is { } showcaseStory && StoryMatchesContinueItem(showcaseStory, item))
            {
                return (showcaseStory, item.PlaylistSlug is null ? null : playlist);
            }
        }

        return null;
    }

    private IEnumerable<MobilePlaylist> EnumerateLuisterPlaylists()
    {
        foreach (var section in _sections)
        {
            if (section.Playlist is not null)
            {
                yield return section.Playlist;
            }

            foreach (var playlist in section.Playlists)
            {
                yield return playlist;
            }
        }
    }

    private static bool StoryMatchesContinueItem(MobileStorySummary story, ContinueListeningItem item) =>
        string.Equals(story.Slug, item.Slug, StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(item.Source) ||
         string.IsNullOrWhiteSpace(story.Source) ||
         string.Equals(story.Source, item.Source, StringComparison.OrdinalIgnoreCase));

    private static MobileStorySummary ToMobileStorySummary(ContinueListeningItem item) =>
        new(
            item.Slug,
            item.Title,
            item.Description,
            item.ImageUrl,
            item.ThumbnailUrl,
            string.IsNullOrWhiteSpace(item.Source) ? "luister" : item.Source,
            IsLocked: false,
            IsFavorite: false,
            DetailUrl: string.Empty,
            DurationSeconds: item.DurationSeconds);

    private static double CalculateContinueProgress(decimal? positionSeconds, decimal? durationSeconds)
    {
        if (positionSeconds is not > 0 || durationSeconds is not > 0)
        {
            return 0;
        }

        return Math.Clamp((double)(positionSeconds.Value / durationSeconds.Value), 0, 1);
    }

    private static string BuildContinueTimeText(decimal? positionSeconds, decimal? durationSeconds)
    {
        if (positionSeconds is not > 0 && durationSeconds is not > 0)
        {
            return "Gereed om voort te luister";
        }

        if (durationSeconds is > 0)
        {
            return $"{FormatContinueTime(positionSeconds)} / {FormatContinueTime(durationSeconds)}";
        }

        return $"{FormatContinueTime(positionSeconds)} geluister";
    }

    private static string FormatContinueTime(decimal? seconds)
    {
        if (seconds is not > 0)
        {
            return "0:00";
        }

        var value = TimeSpan.FromSeconds((double)seconds.Value);
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{(int)value.TotalMinutes}:{value.Seconds:00}";
    }

    private static View BuildInlineNotice(string message) =>
        new Border
        {
            BackgroundColor = Colors.White,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            Padding = 16,
            Content = new Label
            {
                Text = message,
                TextColor = Color.FromArgb("#5F5F5F")
            }
        };

    private static IEnumerable<MobileLuisterSection> FilterSections(IReadOnlyList<MobileLuisterSection> sections, string? query)
    {
        var normalizedQuery = NormalizeSearchValue(query);
        if (string.IsNullOrWhiteSpace(normalizedQuery))
        {
            return sections.Where(SectionHasContent);
        }

        return sections
            .Select(section =>
            {
                if (IsPlaylistCarousel(section))
                {
                    if (IsMyStoriesSection(section))
                        return ContainsNormalized(section.Title, normalizedQuery) ? section : section with
                        {
                            Playlists = section.Playlists.Where(p => ContainsNormalized(p.Title, normalizedQuery)).ToArray()
                        };
                    var filteredPlaylists = FilterPlaylists(section.Playlists, normalizedQuery).ToArray();
                    return section with { Playlists = filteredPlaylists };
                }

                if (section.Playlist is null)
                {
                    return section;
                }

                return FilterPlaylist(section.Playlist, normalizedQuery) is { } playlist
                    ? section with { Playlist = playlist }
                    : section with { Playlist = null };
            })
            .Where(SectionHasContent);
    }

    private static IEnumerable<MobilePlaylist> FilterPlaylists(IReadOnlyList<MobilePlaylist> playlists, string normalizedQuery)
    {
        return playlists
            .Select(playlist => FilterPlaylist(playlist, normalizedQuery))
            .Where(playlist => playlist is not null)
            .Cast<MobilePlaylist>();
    }

    private static MobilePlaylist? FilterPlaylist(MobilePlaylist playlist, string normalizedQuery)
    {
        var playlistMatches =
            ContainsNormalized(playlist.Title, normalizedQuery) ||
            ContainsNormalized(playlist.Description, normalizedQuery) ||
            ContainsNormalized(playlist.Slug, normalizedQuery);
        var matchingStories = playlist.Stories
            .Where(story => StoryMatches(story, normalizedQuery))
            .ToArray();
        var showcaseMatches = playlist.ShowcaseStory is not null &&
            StoryMatches(playlist.ShowcaseStory, normalizedQuery);

        return playlistMatches || matchingStories.Length > 0 || showcaseMatches
            ? playlist with { Stories = playlistMatches ? playlist.Stories : matchingStories }
            : null;
    }

    private static bool StoryMatches(MobileStorySummary story, string normalizedQuery) =>
        ContainsNormalized(story.Title, normalizedQuery) ||
        ContainsNormalized(story.Description, normalizedQuery) ||
        ContainsNormalized(story.Slug, normalizedQuery) ||
        ContainsNormalized(story.Source, normalizedQuery);

    private static bool IsSpeellysteSection(MobileLuisterSection section) =>
        string.Equals(section.Kind, "speellyste", StringComparison.OrdinalIgnoreCase);

    private static bool IsMyStoriesSection(MobileLuisterSection section) =>
        string.Equals(section.Kind, "my-stories", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlaylistCarousel(MobileLuisterSection section) =>
        IsSpeellysteSection(section) || IsMyStoriesSection(section);

    private static bool SectionHasContent(MobileLuisterSection section) =>
        IsPlaylistCarousel(section)
            ? section.Playlists.Count > 0
            : section.Playlist is not null;

    private static bool ContainsNormalized(string? value, string normalizedQuery) =>
        !string.IsNullOrWhiteSpace(value) &&
        NormalizeSearchValue(value).Contains(normalizedQuery, StringComparison.Ordinal);

    private static string NormalizeSearchValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private async Task OpenStoryAsync(MobileStorySummary story)
    {
        await _navigationGate.RunAsync(async () =>
        {
            if (story.IsLocked)
            {
                await OpenPlansAsync(BuildStoryReturnPath(story));
                return;
            }

            await CapturePlayerTransitionBackdropAsync();
            await Shell.Current.GoToAsync(
                $"{nameof(StoryDetailPage)}?slug={Uri.EscapeDataString(story.Slug)}&source=luister",
                animate: false,
                parameters: new Dictionary<string, object>
                {
                    ["preview"] = story
                });
        });
    }

    private void StartImageWarmup()
    {
        _imageWarmupCancellation?.Cancel();
        _imageWarmupCancellation?.Dispose();
        _imageWarmupCancellation = new CancellationTokenSource();
        var warmupCancellation = _imageWarmupCancellation;
        var token = warmupCancellation.Token;
        var imageWarmupMaxImages = IsAndroid ? 56 : 80;
        _isImageWarmupActive = true;

        _ = Task.Run(async () =>
        {
            try
            {
                // Let the first native layout and initial touches settle before
                // starting nonessential disk/network work after launch.
                await Task.Delay(TimeSpan.FromMilliseconds(750), token);
                var imageUrls = EnumeratePrioritizedLuisterImageUrls()
                    .Take(imageWarmupMaxImages)
                    .ToArray();
                await _apiClient.CacheImagesAsync(
                    imageUrls,
                    token,
                    maxImages: imageWarmupMaxImages,
                    maxDegreeOfParallelism: IsAndroid || IsIOS ? 1 : 4);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Image warmup is best-effort; the remote image source remains available.
            }
            finally
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (ReferenceEquals(_imageWarmupCancellation, warmupCancellation))
                    {
                        _isImageWarmupActive = false;
                    }
                });
            }
        }, token);
    }

    private void PauseImageWarmupForScroll()
    {
        if (!_isImageWarmupActive || _imageWarmupCancellation is null)
        {
            return;
        }

        // Treat this as idle-only prefetch. A fast fling gets the CPU and disk
        // budget; visible cells load their own bounded artwork on demand.
        _shouldResumeImageWarmupAfterScroll = true;
        _imageWarmupCancellation.Cancel();
    }

    private void ResumeImageWarmupAfterScroll()
    {
        if (!_shouldResumeImageWarmupAfterScroll || !_isPageActive || !_hasLoaded)
        {
            return;
        }

        _shouldResumeImageWarmupAfterScroll = false;
        StartImageWarmup();
    }

    private IEnumerable<string?> EnumeratePrioritizedLuisterImageUrls()
    {
        if (_continueListeningState.Current is { } continueListening)
        {
            var resolvedStory = ResolveContinueListeningStory(continueListening);
            yield return PageHelpers.ResolveStoryCardImageSource(
                resolvedStory?.Story ?? ToMobileStorySummary(continueListening),
                _apiClient);
        }

        var visibleSections = FilterSections(_sections, _searchEntry.Text).ToArray();

        // Prepare what a vertical fling will reveal first: the showcase and the
        // first visible cards from every row. Previously one worker prepared ten
        // cards from row one before it even reached row two.
        foreach (var section in visibleSections)
        {
            if (IsPlaylistCarousel(section))
            {
                foreach (var playlist in section.Playlists.Take(InitialCarouselWarmupItemCount))
                {
                    yield return playlist.ArtworkUrl;
                }

                continue;
            }

            if (section.Playlist is null)
            {
                continue;
            }

            if (section.Playlist.ShowcaseStory is not null)
            {
                yield return PageHelpers.ResolveStoryCardImageSource(section.Playlist.ShowcaseStory, _apiClient);
                yield return _apiClient.BuildImageUrl(section.Playlist.ShowcaseStory.ImageUrl);
            }

            foreach (var story in section.Playlist.Stories.Take(InitialCarouselWarmupItemCount))
            {
                yield return PageHelpers.ResolveStoryCardImageSource(story, _apiClient);
            }
        }

        // Fill the rest of each horizontal row only after every vertical row has
        // its immediately visible artwork ready.
        foreach (var section in visibleSections)
        {
            if (IsPlaylistCarousel(section))
            {
                foreach (var playlist in section.Playlists
                             .Skip(InitialCarouselWarmupItemCount)
                             .Take(8 - InitialCarouselWarmupItemCount))
                {
                    yield return playlist.ArtworkUrl;
                }

                continue;
            }

            if (section.Playlist is null)
            {
                continue;
            }

            foreach (var story in section.Playlist.Stories
                         .Skip(InitialCarouselWarmupItemCount)
                         .Take(10 - InitialCarouselWarmupItemCount))
            {
                yield return PageHelpers.ResolveStoryCardImageSource(story, _apiClient);
            }
        }
        foreach (var imageUrl in EnumerateLuisterImageUrls())
        {
            yield return imageUrl;
        }
    }
    private IEnumerable<string?> EnumerateLuisterImageUrls()
    {
        foreach (var section in _sections)
        {
            if (IsPlaylistCarousel(section))
            {
                foreach (var playlist in section.Playlists)
                {
                    yield return playlist.ArtworkUrl;
                    if (playlist.ShowcaseStory is not null)
                    {
                        yield return PageHelpers.ResolveStoryCardImageSource(playlist.ShowcaseStory, _apiClient);
                    }

                    foreach (var story in playlist.Stories)
                    {
                        yield return PageHelpers.ResolveStoryCardImageSource(story, _apiClient);
                    }
                }

                continue;
            }

            if (section.Playlist is null)
            {
                continue;
            }

            if (section.Playlist.ShowcaseStory is not null)
            {
                yield return PageHelpers.ResolveStoryCardImageSource(section.Playlist.ShowcaseStory, _apiClient);
            }

            foreach (var story in section.Playlist.Stories)
            {
                yield return PageHelpers.ResolveStoryCardImageSource(story, _apiClient);
            }
        }
    }

    internal static async Task OpenPlaylistFromNotificationAsync(string slug)
    {
        await Shell.Current.GoToAsync("//Luister", animate: false);
        if (Shell.Current.CurrentPage is not LuisterPage page) return;
        var session = page._sessionState.Current;
        var token = page._pageActivityCancellation?.Token ?? default;
        var response = await page._apiClient.GetLuisterAsync(token);
        if (token.IsCancellationRequested || Shell.Current.CurrentPage != page ||
            !MobileStoryAccessRefresh.HasSameAccess(session, page._sessionState.Current)) return;
        if (response is not null && MobileStoryAccessRefresh.FindPlaylist(response, slug) is { PersonalPlaylistId: null } playlist)
            await page.OpenPlaylistAsync(playlist, fromNotification: true);
        else
            await page.DisplayAlertAsync("Speellys", "Hierdie speellys is tans nie beskikbaar nie.", "Reg so");
    }

    private Task OpenPlaylistAsync(MobilePlaylist selectedPlaylist, bool fromNotification = false) =>
        _navigationGate.RunAsync(async () =>
        {
            if (selectedPlaylist.PersonalPlaylistId is { } id)
            {
                var detail = await LoadOwnedPlaylistAsync(id);
                if (detail is null) return;
                await Shell.Current.GoToAsync(nameof(PlaylistDetailPage),
                    new ShellNavigationQueryParameters { ["playlist"] = detail });
                return;
            }

            // A filtered carousel can contain only the stories that matched the search.
            var playlist = fromNotification ? selectedPlaylist : EnumerateLuisterPlaylists().FirstOrDefault(candidate =>
                string.Equals(candidate.Slug, selectedPlaylist.Slug, StringComparison.OrdinalIgnoreCase)) ?? selectedPlaylist;
            var firstStory = playlist.Stories.FirstOrDefault(story => !story.IsLocked)
                ?? playlist.Stories.FirstOrDefault();
            if (firstStory is null)
            {
                await DisplayAlertAsync("Speellys", "Geen stories is tans beskikbaar nie.", "Reg so");
                return;
            }

            _playlistPlaybackState.Set(playlist, firstStory);
            await Shell.Current.GoToAsync(
                nameof(PlaylistStoriesPage),
                animate: false,
                parameters: new Dictionary<string, object>
                {
                    ["playlist"] = playlist
                });
        });

    private async Task<MobilePlaylist?> LoadOwnedPlaylistAsync(Guid id)
    {
        var session = _sessionState.Current;
        if (!session.IsSignedIn || !string.Equals(_personalSectionOwner, session.Email, StringComparison.OrdinalIgnoreCase)) return null;
        var token = _pageActivityCancellation?.Token ?? default;
        try
        {
            var playlist = await _apiClient.GetPersonalPlaylistAsync(id, token);
            if (token.IsCancellationRequested || !MobileStoryAccessRefresh.HasSameAccess(session, _sessionState.Current)) return null;
            if (playlist is null)
                await DisplayAlertAsync("Speellys", "Hierdie speellys is nie meer beskikbaar nie.", "Reg so");
            return playlist;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            _analytics.TrackRecoverableFailure(ex, "personal_playlist_load_failed");
            if (!token.IsCancellationRequested)
                await DisplayAlertAsync("Speellys", "Ons kon nie die speellys laai nie. Probeer asseblief weer.", "Reg so");
            return null;
        }
    }

    private async Task<(MobileStorySummary Story, MobilePlaylist? Playlist)?> ResolveContinuePlaybackAsync(ContinueListeningItem item)
    {
        var cached = ResolveContinueListeningStory(item);
        if (cached is { } resolved)
            return (resolved.Story, resolved.Playlist);

        var fallback = ToMobileStorySummary(item);
        if (_storyPlaybackSession.IsCurrentStory(fallback) || !Guid.TryParse(item.PlaylistSlug, out var id) ||
            !EnumerateLuisterPlaylists().Any(p => p.PersonalPlaylistId == id))
            return (fallback, null);

        var playlist = await LoadOwnedPlaylistAsync(id);
        if (playlist is null) return null;
        var story = playlist.Stories.FirstOrDefault(s => StoryMatchesContinueItem(s, item));
        return story is null ? (fallback, null) : (story, playlist);
    }

    private async Task OpenContinueListeningAsync(ContinueListeningItem item)
    {
        await _navigationGate.RunAsync(async () =>
        {
            if (await ResolveContinuePlaybackAsync(item) is not { } resolvedStory) return;
            var story = MergeContinueListeningMetadata(resolvedStory.Story, item);
            var queue = _storyPlaybackSession.IsCurrentStory(story)
                ? _storyPlaybackSession.Current!.PlaybackQueue
                : PlaylistPlaybackState.ForStory(resolvedStory.Playlist, story, item.AutoplayEnabled);
            await OpenPlaylistStoryCoreAsync(story, queue);
        });
    }

    private async Task StartContinueListeningAsync(ContinueListeningItem item)
    {
        await _navigationGate.RunAsync(async () =>
        {
            if (await ResolveContinuePlaybackAsync(item) is not { } resolvedStory) return;
            var story = MergeContinueListeningMetadata(resolvedStory.Story, item);

            if (_storyPlaybackSession.IsCurrentStory(story))
            {
                await _storyPlaybackSession.ResumeAsync();
                return;
            }

            try
            {
                var detail = await _apiClient.GetStoryAsync(story.Slug, story.Source);
                if (detail is null)
                {
                    await DisplayAlertAsync(
                        "Kon nie speel nie",
                        "Dié storie kon nie nou gelaai word nie. Probeer asseblief weer.",
                        "Reg so");
                    return;
                }

                if (detail.RequiresSubscription)
                {
                    await PageHelpers.OpenPlansForStoryAsync(detail.Story, _sessionState);
                    return;
                }

                if (string.IsNullOrWhiteSpace(detail.AudioUrl))
                {
                    await DisplayAlertAsync(
                        "Kon nie speel nie",
                        "Geen audio is tans vir dié storie beskikbaar nie.",
                        "Reg so");
                    return;
                }

                var playbackStory = MergeContinueListeningMetadata(detail.Story, item);
                var playlist = resolvedStory.Playlist;
                var queue = PlaylistPlaybackState.ForStory(playlist, playbackStory, item.AutoplayEnabled);

                var playbackUrl = await _apiClient.PrepareAudioPlaybackSourceAsync(
                    detail.AudioUrl,
                    playbackStory.Slug,
                    playbackStory.Source);
                await _storyPlaybackSession.PlayAsync(
                    playbackUrl,
                    playbackStory,
                    _apiClient.BuildImageUrl(playbackStory.ImageUrl),
                    queue.Slug,
                    queue.Title,
                    playbackStory.DurationSeconds ?? item.DurationSeconds,
                    originPlaylist: playlist,
                    playbackQueue: queue);
            }
            catch (Exception ex)
            {
                _analytics.TrackException(ex, "mobile_continue_listening_play_failed", new Dictionary<string, object>
                {
                    ["story_slug"] = story.Slug,
                    ["story_source"] = story.Source
                });
                await DisplayAlertAsync(
                    "Kon nie speel nie",
                    "Die audio kon nie nou begin nie. Probeer asseblief weer.",
                    "Reg so");
            }
        });
    }

    private static MobileStorySummary MergeContinueListeningMetadata(MobileStorySummary story, ContinueListeningItem item) =>
        story with
        {
            ImageUrl = string.IsNullOrWhiteSpace(story.ImageUrl) ? item.ImageUrl : story.ImageUrl,
            ThumbnailUrl = string.IsNullOrWhiteSpace(story.ThumbnailUrl) ? item.ThumbnailUrl : story.ThumbnailUrl,
            DurationSeconds = story.DurationSeconds is > 0 ? story.DurationSeconds : item.DurationSeconds
        };

    private async Task OpenPlaylistStoryAsync(MobileStorySummary story, MobilePlaylist playlist)
    {
        await _navigationGate.RunAsync(() => OpenPlaylistStoryCoreAsync(story, PlaylistPlaybackState.ForStory(playlist, story)));
    }

    private async Task OpenPlaylistStoryCoreAsync(MobileStorySummary story, PlaylistPlaybackState queue)
    {
        if (story.IsLocked)
        {
            await OpenPlansAsync(BuildStoryReturnPath(story));
            return;
        }

        await CapturePlayerTransitionBackdropAsync();
        await Shell.Current.GoToAsync(
            $"{nameof(StoryDetailPage)}?slug={Uri.EscapeDataString(story.Slug)}&source={Uri.EscapeDataString(story.Source)}",
            animate: false,
            parameters: new Dictionary<string, object>
            {
                ["preview"] = story,
                ["playbackQueue"] = queue
            });
    }

    private Task OpenPlansAsync(string? returnUrl = null) =>
        PageHelpers.OpenPlansAsync(_sessionState, returnUrl);

    private static string BuildStoryReturnPath(MobileStorySummary story)
    {
        var source = string.Equals(story.Source, "gratis", StringComparison.OrdinalIgnoreCase)
            ? "gratis"
            : "luister";
        return $"/{source}/{Uri.EscapeDataString(story.Slug)}";
    }

    private async Task CapturePlayerTransitionBackdropAsync()
    {
        try
        {
            await _transitionBackdropState.CaptureAsync();
        }
        catch
        {
            // Transition backdrop capture should never block opening the player.
        }
    }

    private async Task DownloadStoryAsync(MobileStorySummary story, Button sourceButton)
    {
        var downloadKey = BuildDownloadRequestKey(story);
        if (_downloadRequestsInFlight.Contains(downloadKey))
        {
            return;
        }

        try
        {
            if (_sessionState.Current.IsSignedIn)
            {
                // Entitlements can change while an existing login remains open.
                // Refresh before consulting the offline library or requesting the
                // signed audio URL so the current account state is authoritative.
                await _apiClient.GetSessionAsync();
            }

            var playableDownloads = await _offlineDownloadService.GetPlayableDownloadsAsync();
            if (playableDownloads.Any(download =>
                    string.Equals(
                        BuildDownloadRequestKey(download.Slug, download.Source),
                        downloadKey,
                        StringComparison.OrdinalIgnoreCase)))
            {
                _downloadedStoryKeys.Add(downloadKey);
                ApplyDownloadOverlayState(sourceButton, OfflineDownloadState.Downloaded, story);
                RefreshVisibleDownloadStates();
                return;
            }

            _downloadRequestsInFlight.Add(downloadKey);
            ApplyDownloadOverlayState(sourceButton, OfflineDownloadState.Downloading, story);
            RefreshVisibleDownloadStates();

            var detail = await _apiClient.GetStoryAsync(story.Slug, story.Source);
            if (detail is null || detail.RequiresSubscription || string.IsNullOrWhiteSpace(detail.AudioUrl))
            {
                await DisplayAlertAsync(
                    "Nie beskikbaar nie",
                    "Hierdie storie kan nie tans afgelaai word nie.",
                    "Reg so");
                return;
            }

            if (!await ConfirmCellularDownloadAsync())
            {
                return;
            }

            await _offlineDownloadService.DownloadAsync(detail);
            _downloadedStoryKeys.Add(downloadKey);
            ApplyDownloadOverlayState(sourceButton, OfflineDownloadState.Downloaded, story);
            RefreshVisibleDownloadStates();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Kon nie aflaai nie", OfflineDownloadException.UserMessage(ex), "Reg so");
        }
        finally
        {
            _downloadRequestsInFlight.Remove(downloadKey);
            var state = _downloadedStoryKeys.Contains(downloadKey)
                ? OfflineDownloadState.Downloaded
                : OfflineDownloadState.NotDownloaded;
            ApplyDownloadOverlayState(sourceButton, state, story);
            RefreshVisibleDownloadStates();
        }
    }

    private async Task<bool> ConfirmCellularDownloadAsync()
    {
        if (!Connectivity.Current.ConnectionProfiles.Contains(ConnectionProfile.Cellular))
        {
            return true;
        }

        return await DisplayAlertAsync(
            "Mobiele data",
            "Hierdie aflaai kan mobiele data gebruik. Wil jy voortgaan?",
            "Laai af",
            "Kanselleer");
    }

    private async Task ToggleFavoriteAsync(MobileStorySummary story)
    {
        if (!_sessionState.Current.IsSignedIn)
        {
            await DisplayAlertAsync("Teken in", "Teken eers in om gunstelinge te stoor.", "Reg so");
            return;
        }

        var favoriteKey = BuildFavoriteRequestKey(story);
        if (!_favoriteRequestsInFlight.Add(favoriteKey))
        {
            return;
        }

        var previousIsFavorite = story.IsFavorite;
        UpdateFavoriteState(story.Slug, !previousIsFavorite);
        UpdateVisibleFavoriteState(story.Slug, !previousIsFavorite);
        try
        {
            var isFavorite = await _apiClient.SetFavoriteAsync(story.Slug, story.Source, !previousIsFavorite);
            UpdateFavoriteState(story.Slug, isFavorite);
            UpdateVisibleFavoriteState(story.Slug, isFavorite);
        }
        catch (Exception ex)
        {
            UpdateFavoriteState(story.Slug, previousIsFavorite);
            UpdateVisibleFavoriteState(story.Slug, previousIsFavorite);
            await DisplayAlertAsync("Kon nie stoor nie", ex.Message, "Reg so");
        }
        finally
        {
            _favoriteRequestsInFlight.Remove(favoriteKey);
        }
    }

    private static string BuildFavoriteRequestKey(MobileStorySummary story) =>
        $"{story.Source}:{story.Slug}";

    private static string BuildDownloadRequestKey(MobileStorySummary story) =>
        BuildDownloadRequestKey(story.Slug, story.Source);

    private static string BuildDownloadRequestKey(string slug, string source) =>
        $"{source}:{slug}";

    private void UpdateFavoriteState(string slug, bool isFavorite)
    {
        _sections = _sections
            .Select(section => section with
            {
                Playlist = section.Playlist is null
                    ? null
                    : UpdatePlaylistFavoriteState(section.Playlist, slug, isFavorite),
                Playlists = section.Playlists
                    .Select(playlist => UpdatePlaylistFavoriteState(playlist, slug, isFavorite))
                    .ToArray()
            })
            .ToArray();
    }

    private IReadOnlyList<MobileLuisterSection> ApplyCurrentFavoriteState(IReadOnlyList<MobileLuisterSection> sections)
    {
        var favoriteSlugs = (_sessionState.Current.FavoriteStorySlugs ?? Array.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (favoriteSlugs.Count == 0)
        {
            return sections
                .Select(section => ApplyFavoriteSetToSection(section, favoriteSlugs))
                .ToArray();
        }

        return sections
            .Select(section => ApplyFavoriteSetToSection(section, favoriteSlugs))
            .ToArray();
    }

    private static MobileLuisterSection ApplyFavoriteSetToSection(
        MobileLuisterSection section,
        IReadOnlySet<string> favoriteSlugs) =>
        section with
        {
            Playlist = section.Playlist is null ? null : ApplyFavoriteSetToPlaylist(section.Playlist, favoriteSlugs),
            Playlists = section.Playlists
                .Select(playlist => ApplyFavoriteSetToPlaylist(playlist, favoriteSlugs))
                .ToArray()
        };

    private static MobilePlaylist ApplyFavoriteSetToPlaylist(
        MobilePlaylist playlist,
        IReadOnlySet<string> favoriteSlugs) =>
        playlist with
        {
            Stories = playlist.Stories
                .Select(story => story with { IsFavorite = favoriteSlugs.Contains(story.Slug) })
                .ToArray(),
            ShowcaseStory = playlist.ShowcaseStory is null
                ? null
                : playlist.ShowcaseStory with { IsFavorite = favoriteSlugs.Contains(playlist.ShowcaseStory.Slug) }
        };

    private static MobilePlaylist UpdatePlaylistFavoriteState(MobilePlaylist playlist, string slug, bool isFavorite) =>
        playlist with
        {
            Stories = playlist.Stories
                .Select(story => UpdateStoryFavoriteState(story, slug, isFavorite))
                .ToArray(),
            ShowcaseStory = playlist.ShowcaseStory is null ? null : UpdateStoryFavoriteState(playlist.ShowcaseStory, slug, isFavorite)
        };

    private static MobileStorySummary UpdateStoryFavoriteState(MobileStorySummary story, string slug, bool isFavorite) =>
        string.Equals(story.Slug, slug, StringComparison.OrdinalIgnoreCase)
            ? story with { IsFavorite = isFavorite }
            : story;

    private interface IFavoriteStateTarget
    {
        void UpdateFavoriteState(string slug, bool isFavorite);
    }

    private interface IDownloadStateTarget
    {
        void RefreshDownloadState();
    }

    private sealed record RankedLuisterStory(MobileStorySummary Story, int Rank);

    private sealed record ReusableStoryCarouselItem(
        MobilePlaylist Playlist,
        MobileStorySummary Story,
        int? Rank);

    private enum OortjiesPeekSide
    {
        Left,
        Right,
        Top,
        Bottom
    }

    private sealed record OortjiesPeekPlacement(
        double HiddenX,
        double HiddenY,
        double VisibleX,
        double VisibleY,
        double WiggleX,
        double WiggleY,
        double JumpX,
        double JumpY,
        double Rotation);

    private enum LuisterFeedItemKind
    {
        Loading,
        Search,
        Account,
        ContinueListening,
        Notice,
        PlaylistShowcase,
        PlaylistSection
    }

    private sealed record LuisterFeedItem(
        LuisterFeedItemKind Kind,
        string? Message = null,
        string Title = "",
        IReadOnlyList<MobilePlaylist>? PlaylistsValue = null,
        MobilePlaylist? Playlist = null,
        MobileLuisterSection? Section = null,
        int IndexWithinShape = 0)
    {
        public IReadOnlyList<MobilePlaylist> Playlists => PlaylistsValue ?? Array.Empty<MobilePlaylist>();

        public static LuisterFeedItem Loading() => new(LuisterFeedItemKind.Loading);

        public static LuisterFeedItem Search() => new(LuisterFeedItemKind.Search);

        public static LuisterFeedItem Account() => new(LuisterFeedItemKind.Account);

        public static LuisterFeedItem ContinueListening() => new(LuisterFeedItemKind.ContinueListening);

        public static LuisterFeedItem Notice(string message) => new(LuisterFeedItemKind.Notice, Message: message);

        public static LuisterFeedItem PlaylistShowcase(MobileLuisterSection section, int index) =>
            new(
                LuisterFeedItemKind.PlaylistShowcase,
                Title: section.Title,
                PlaylistsValue: section.Playlists,
                Section: section,
                IndexWithinShape: index);

        public static LuisterFeedItem PlaylistSection(MobilePlaylist playlist, int index) =>
            new(LuisterFeedItemKind.PlaylistSection, Playlist: playlist, IndexWithinShape: index);
    }

}
