using Shink.Mobile.Models;
using Shink.Mobile.Services;
#if IOS
using Shink.Mobile.Platforms.iOS;
#endif
using Microsoft.Maui.Authentication;
using MauiEntry = Microsoft.Maui.Controls.Entry;
using MauiScrollView = Microsoft.Maui.Controls.ScrollView;

namespace Shink.Mobile.Pages;

[QueryProperty(nameof(ReturnUrl), "returnUrl")]
public sealed class AccountPage : ContentPage, IQueryAttributable
{
    private static readonly Thickness SignedInTopBarMargin = new(18, 18, 18, 0);

    private enum AuthPanelMode
    {
        Landing,
        SignIn,
        SignUp
    }

    private readonly MobileApiClient _apiClient;
    private readonly SessionState _sessionState;
    private readonly MobilePushService _push;
#if IOS
    private readonly AppleSignInService _appleSignInService = new();
#endif
    private readonly Label _statusLabel;
    private readonly VerticalStackLayout _signedInState;
    private readonly VerticalStackLayout _signedOutState;
    private ContentView? _authPanelContentHost;
    private readonly BoxView _authPanelTopSpacer;
    private readonly MauiScrollView _accountScrollView;
    private VerticalStackLayout? _authHeroStack;
    private Image? _authLogoImage;
    private Label? _authWelcomeLabel;
    private Label? _authIntroLabel;
    private Label? _authTaglineLabel;
    private Image? _authCharacterImage;
    private Grid? _authPanelFrame;
    private Border? _authPanelBackground;
    private View? _authHero;
    private View? _signupMethods;
    private View? _signupEmailForm;
    private Button? _signupSubmitButton;
    private readonly BoxView _signupBackground;
    private bool _isSignupEmailSelected;
    internal bool IsFullAccessSignup { get; private set; }
    private AuthPanelMode _authPanelMode = AuthPanelMode.Landing;
    private double _lastLandingLayoutHeight = -1;
    private double _lastAuthLayoutWidth = -1;
    private bool _hasLoadedSession;
    private bool _isAuthRequestInFlight;
    private bool _isSessionStateSubscribed;
#if ANDROID
    private AndroidX.Activity.OnBackPressedCallback? _authBackCallback;
#endif

    public string? ReturnUrl { get; set; }

    public AccountPage(
        MobileApiClient apiClient,
        SessionState sessionState,
        StoryPlaybackSession storyPlaybackSession,
        MobilePushService push)
    {
        _apiClient = apiClient;
        _sessionState = sessionState;
        _push = push;
        Title = "Rekening";
        BackgroundColor = Color.FromArgb("#0D6F73");
        SafeAreaEdges = SafeAreaEdges.None;
        Shell.SetNavBarIsVisible(this, false);

        _statusLabel = new Label
        {
            TextColor = Color.FromArgb("#5F5F5F"),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            IsVisible = false
        };
        var hasCachedSession = _sessionState.Current.IsSignedIn;
        _signedInState = new VerticalStackLayout { Spacing = 0, IsVisible = hasCachedSession };
        _signedOutState = new VerticalStackLayout { Spacing = 0, IsVisible = !hasCachedSession };
        _authPanelTopSpacer = new BoxView
        {
            Color = Colors.Transparent,
            HeightRequest = 0,
            IsVisible = false,
            InputTransparent = true
        };
        ApplySessionState();

        _accountScrollView = new MauiScrollView
        {
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.SoftInput),
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { _signedInState, _signedOutState }
            }
        };
        _accountScrollView.SizeChanged += (_, _) => UpdateAuthPanelTopSpacer();
#if IOS
        _accountScrollView.HandlerChanged += (_, _) =>
        {
            if (_accountScrollView.Handler?.PlatformView is UIKit.UIScrollView nativeScrollView)
            {
                // Keep overflow scrolling, without dragging a form that already fits.
                nativeScrollView.AlwaysBounceVertical = false;
                nativeScrollView.Bounces = false;
            }
        };
#endif

        _signupBackground = new BoxView
        {
            IsVisible = false,
            InputTransparent = true,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb("#3F9CAD"), 0),
                    new GradientStop(Color.FromArgb("#68B6A5"), 0.48f),
                    new GradientStop(Color.FromArgb("#D8D572"), 1)
                }
            }
        };
        var pageContent = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Children =
            {
                new Image
                {
                    Source = "schink_background.jpeg",
                    Aspect = Aspect.AspectFill,
                    Opacity = 0.48,
                    InputTransparent = true
                },
                new BoxView
                {
                    Color = Color.FromArgb("#15B5BC"),
                    Opacity = 0.48,
                    InputTransparent = true
                },
                _signupBackground,
                _accountScrollView
            }
        };
        Content = PersistentPlaybackHost.Wrap(pageContent, storyPlaybackSession, edgeToEdge: true);

    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateAuthPanelTopSpacer();
        if (height > 0 && (Math.Abs(_lastLandingLayoutHeight - height) > 1 ||
            Math.Abs(_lastAuthLayoutWidth - width) > 1))
        {
            _lastLandingLayoutHeight = height;
            _lastAuthLayoutWidth = width;
            ApplyLandingLayoutMetrics();
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        UpdateSystemBackHandling();
        SubscribePageEvents();
        if (_hasLoadedSession)
        {
            return;
        }

        _hasLoadedSession = true;
        await RefreshSessionAsync();
    }

    protected override void OnDisappearing()
    {
#if ANDROID
        _authBackCallback?.Remove();
        _authBackCallback?.Dispose();
        _authBackCallback = null;
#endif
        UnsubscribePageEvents();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed() =>
        TryReturnToAuthLanding() || base.OnBackButtonPressed();

    private bool TryReturnToAuthLanding()
    {
        if (_sessionState.Current.IsSignedIn || _authPanelMode == AuthPanelMode.Landing)
        {
            return false;
        }

        if (!_isAuthRequestInFlight)
        {
            if (_authPanelMode == AuthPanelMode.SignUp && _isSignupEmailSelected)
            {
                ShowSignupEmailForm(false);
                return true;
            }
            if (IsFullAccessSignup && _authPanelMode == AuthPanelMode.SignUp)
            {
                _ = Shell.Current.GoToAsync("..", animate: true);
                return true;
            }
            SetAuthPanelMode(AuthPanelMode.Landing);
        }

        return true;
    }

    private void UpdateSystemBackHandling()
    {
#if ANDROID
        // Root Shell pages do not receive OnBackButtonPressed in this MAUI version.
        // Enable the native callback only while an authentication form is open.
        if (_authBackCallback is null &&
            Platform.CurrentActivity is AndroidX.Activity.ComponentActivity activity)
        {
            _authBackCallback = new AuthBackCallback(this);
            activity.OnBackPressedDispatcher.AddCallback(activity, _authBackCallback);
        }
        if (_authBackCallback is not null)
        {
            _authBackCallback.Enabled = !_sessionState.Current.IsSignedIn &&
                _authPanelMode != AuthPanelMode.Landing;
        }
#endif
    }

#if ANDROID
    private sealed class AuthBackCallback(AccountPage page) : AndroidX.Activity.OnBackPressedCallback(false)
    {
        public override void HandleOnBackPressed() => page.TryReturnToAuthLanding();
    }
#endif

    private void SubscribePageEvents()
    {
        if (_isSessionStateSubscribed)
        {
            return;
        }

        _sessionState.Changed += OnSessionStateChanged;
        _isSessionStateSubscribed = true;
    }

    private void UnsubscribePageEvents()
    {
        if (!_isSessionStateSubscribed)
        {
            return;
        }

        _sessionState.Changed -= OnSessionStateChanged;
        _isSessionStateSubscribed = false;
    }

    private void OnSessionStateChanged(MobileSession session)
    {
        MainThread.BeginInvokeOnMainThread(ApplySessionState);
    }

    private void BuildSignedOutState()
    {
        _signedOutState.Children.Clear();
        _authHero = BuildAuthHero();
        _authHero.IsVisible = _authPanelMode == AuthPanelMode.Landing;
        UpdateAuthPanelTopSpacer();
        _signedOutState.Children.Add(_authPanelTopSpacer);
        _signedOutState.Children.Add(_authHero);
        _signedOutState.Children.Add(BuildAuthPanel());
    }

    private static ImageSource CreatePackageImageSource(string fileName) =>
        ImageSource.FromStream(_ => FileSystem.OpenAppPackageFileAsync(fileName));

    private View BuildAuthHero()
    {
        var metrics = GetLandingLayoutMetrics();
        _authLogoImage = new Image
        {
            Source = CreatePackageImageSource("schink_stories_logo_white_raw.png"),
            BackgroundColor = Colors.Transparent,
            HeightRequest = metrics.LogoHeight,
            Aspect = Aspect.AspectFit,
            Margin = metrics.LogoMargin
        };
        _authWelcomeLabel = new Label
        {
            FontSize = metrics.TitleFontSize,
            FontFamily = "serif",
            LineHeight = 1.02,
            TextColor = Color.FromArgb("#F9FBFA"),
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = metrics.TitleMargin,
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span
                    {
                        Text = "\"Rustige, opbouende",
                        FontAttributes = FontAttributes.Bold
                    },
                    new Span
                    {
                        Text = "\nAfrikaanse storietyd.\"",
                        FontAttributes = FontAttributes.Bold | FontAttributes.Italic,
                        FontSize = metrics.TitleSublineFontSize
                    }
                }
            },
            Shadow = new Shadow
            {
                Brush = Brush.Black,
                Offset = new Point(0, 2),
                Radius = 6,
                Opacity = 0.28f
            }
        };
        _authIntroLabel = new Label
        {
            TextColor = Colors.White,
            FontSize = metrics.IntroFontSize,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap,
            Margin = metrics.IntroMargin,
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "Rustige, opbouende " },
                    new Span
                    {
                        Text = "Afrikaanse storietyd",
                        FontAttributes = FontAttributes.Bold
                    },
                    new Span { Text = "." }
                }
            },
            Shadow = new Shadow
            {
                Brush = Brush.Black,
                Offset = new Point(0, 1),
                Radius = 4,
                Opacity = 0.22f
            }
        };
        _authTaglineLabel = new Label
        {
            Text = "R 99 per maand. Kanselleer enige tyd.",
            TextColor = Color.FromArgb("#FFF7E8"),
            FontSize = metrics.TaglineFontSize,
            FontAttributes = FontAttributes.Bold | FontAttributes.Italic,
            HorizontalTextAlignment = TextAlignment.Center,
            LineHeight = 1.1,
            Margin = metrics.TaglineMargin
        };
        _authCharacterImage = new Image
        {
            Source = "schink_login_mouse.png",
            HeightRequest = metrics.CharacterHeight,
            Aspect = Aspect.AspectFit,
            Margin = metrics.CharacterMargin
        };
        _authHeroStack = new VerticalStackLayout
        {
            Padding = metrics.HeroPadding,
            Spacing = metrics.HeroSpacing,
            Children =
            {
                _authCharacterImage,
                _authLogoImage,
                _authWelcomeLabel
            }
        };
        MobileResponsiveLayout.ApplyCenteredContent(_authHeroStack, Width, 760);
        return _authHeroStack;
    }

    private View BuildAuthPanel()
    {
        var metrics = GetLandingLayoutMetrics();
        _authPanelContentHost = new ContentView
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Start,
            Padding = metrics.PanelPadding
        };
        RenderAuthFormContent();

        _authPanelBackground = new Border
        {
            BackgroundColor = _authPanelMode == AuthPanelMode.Landing
                ? Colors.Transparent
                : Color.FromArgb("#FFF7E8"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 34 },
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        _authPanelFrame = new Grid
        {
            Margin = metrics.PanelMargin,
            Children =
            {
                _authPanelBackground,
                _authPanelContentHost
            }
        };
        _authPanelFrame.SizeChanged += (_, _) => UpdateAuthPanelTopSpacer();
        ApplyAuthPanelFrameLayout();
        return _authPanelFrame;
    }

    private View BuildModeButton(string text, AuthPanelMode mode, bool isPrimary)
    {
        var metrics = GetLandingLayoutMetrics();
        var isLanding = _authPanelMode == AuthPanelMode.Landing;
        if (isLanding)
        {
            var landingLabel = new Label
            {
                Text = text,
                TextColor = Colors.White,
                FontAttributes = FontAttributes.Bold,
                FontFamily = "sans-serif",
                FontSize = metrics.ModeButtonFontSize,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
                InputTransparent = true
            };
            var landingButton = new Border
            {
                BackgroundColor = Color.FromArgb("#383A48"),
                Stroke = Color.FromArgb("#30323F"),
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 18 },
                HeightRequest = metrics.ModeButtonHeight,
                MinimumHeightRequest = metrics.ModeButtonHeight,
                Padding = metrics.ModeButtonPadding,
                HorizontalOptions = LayoutOptions.Fill,
                Content = landingLabel,
                Shadow = new Shadow
                {
                    Brush = Brush.Black,
                    Offset = new Point(0, 4),
                    Radius = 12,
                    Opacity = 0.18f
                }
            };
            var landingTap = new TapGestureRecognizer();
            landingTap.Tapped += (_, _) => SetAuthPanelMode(mode);
            landingButton.GestureRecognizers.Add(landingTap);
            return landingButton;
        }

        var buttonHeight = isLanding ? metrics.ModeButtonHeight : 78;
        var labelColor = isPrimary ? Colors.White : Color.FromArgb("#243238");
        var icon = new Image
        {
            Source = mode == AuthPanelMode.SignIn
                ? "auth_icon_user_white_rendered.png"
                : "auth_icon_pencil_gold_rendered.png",
            WidthRequest = isLanding ? metrics.ModeIconSize : 42,
            HeightRequest = isLanding ? metrics.ModeIconSize : 42,
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        var label = new Label
        {
            Text = text,
            TextColor = labelColor,
            FontAttributes = FontAttributes.Bold,
            FontFamily = "serif",
            FontSize = isLanding ? metrics.ModeButtonFontSize : 25,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            InputTransparent = true
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(label, 1);

        var button = new Border
        {
            BackgroundColor = isPrimary ? Color.FromArgb("#146D69") : Color.FromArgb("#FFFCF5"),
            Stroke = isPrimary ? Color.FromArgb("#146D69") : Color.FromArgb("#E8B52F"),
            StrokeThickness = isPrimary ? 0 : 2,
            StrokeShape = new RoundRectangle { CornerRadius = 26 },
            HeightRequest = buttonHeight,
            MinimumHeightRequest = buttonHeight,
            Padding = isLanding ? metrics.ModeButtonPadding : new Thickness(18, 12),
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Content = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = isLanding ? metrics.ModeIconColumnWidth : 48 },
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = isLanding ? metrics.ModeIconColumnWidth : 48 }
                },
                Children =
                {
                    icon,
                    label
                },
                InputTransparent = true
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => SetAuthPanelMode(mode);
        button.GestureRecognizers.Add(tap);
        return button;
    }

    private void RenderAuthFormContent()
    {
        if (_authPanelContentHost is null)
        {
            return;
        }

        // Detach reused labels while the old layout still owns its native views.
        // Android cannot add a label to a new layout while its old parent retains it.
        DetachStatusLabel();
        if (_authTaglineLabel?.Parent is Layout taglineParent)
        {
            taglineParent.Remove(_authTaglineLabel);
        }
        _authPanelContentHost.Content = null;
        var metrics = GetLandingLayoutMetrics();

        if (_authPanelMode == AuthPanelMode.Landing)
        {
            var landingContent = new VerticalStackLayout
            {
                Spacing = metrics.PanelContentSpacing,
                Children =
                {
                    BuildModeButton("Teken In", AuthPanelMode.SignIn, true),
                    BuildModeButton("Teken op", AuthPanelMode.SignUp, true),
                    _authTaglineLabel ?? new Label
                    {
                        Text = "R 99 per maand. Kanselleer enige tyd.",
                        TextColor = Color.FromArgb("#FFF7E8"),
                        FontSize = metrics.TaglineFontSize,
                        FontAttributes = FontAttributes.Bold | FontAttributes.Italic,
                        HorizontalTextAlignment = TextAlignment.Center,
                        Margin = metrics.TaglineMargin
                    }
                }
            };
            _authPanelContentHost.Content = landingContent;
            return;
        }

        var isSignup = _authPanelMode == AuthPanelMode.SignUp;
        var formContent = new StackLayout
        {
            Spacing = isSignup ? 12 : 14,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Start
        };

        formContent.Children.Add(isSignup ? BuildSignupHeader() : BuildAuthPanelHeader("Teken in"));
        formContent.Children.Add(_statusLabel);

        var emailConsent = new CheckBox { IsChecked = true, Color = Color.FromArgb("#243238") };
        var emailConsentLabel = new Label
        {
            Text = "Ontvang nuus en storiewenke per e-pos",
            TextColor = Color.FromArgb("#243238"),
            FontSize = isSignup ? 12 : 14,
            FontFamily = isSignup ? "Poppins" : null,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        var emailConsentRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new() { Width = GridLength.Auto },
                new() { Width = GridLength.Star }
            },
            ColumnSpacing = 8
        };
        emailConsentRow.Add(emailConsent, 0, 0);
        emailConsentRow.Add(emailConsentLabel, 1, 0);
        SemanticProperties.SetDescription(emailConsent, "Ontvang nuus en storiewenke per e-pos, opsioneel");
        if (isSignup)
        {
            emailConsent.Color = Color.FromArgb("#00865D");
            emailConsentLabel.TextColor = Color.FromArgb("#45616A");
            emailConsentRow.HorizontalOptions = LayoutOptions.Center;
            emailConsentRow.ColumnDefinitions[1].Width = GridLength.Auto;
        }

        if (_authPanelMode is AuthPanelMode.SignIn or AuthPanelMode.SignUp)
        {
            var loginEmailEntry = CreateEntry("E-pos", Keyboard.Email);
            var loginPasswordEntry = CreateEntry("Wagwoord", isPassword: true);
            var loginLabel = new Label
            {
                Text = "Teken in",
                TextColor = Colors.White,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            };
            var loginSpinner = new ActivityIndicator
            {
                Color = Colors.White,
                WidthRequest = 22,
                HeightRequest = 22,
                IsRunning = false,
                IsVisible = false,
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            var loginButton = new Border
            {
                BackgroundColor = Color.FromArgb("#146D69"),
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 24 },
                HeightRequest = 54,
                Content = new Grid
                {
                    Children =
                    {
                        loginLabel,
                        loginSpinner
                    }
                }
            };
            var googleButton = BuildGoogleSignInButton(out var googleLabel, out var googleSpinner, isSignup);
            if (isSignup)
            {
                SemanticProperties.SetDescription(googleButton, "Gaan voort met Google");
            }
#if IOS
            var appleButton = new AppleSignInButton
            {
                HeightRequest = isSignup ? 48 : 58,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Start
            };
#endif
            var loginTap = new TapGestureRecognizer();
            loginTap.Tapped += async (_, _) =>
            {
                if (_isAuthRequestInFlight)
                {
                    return;
                }

                SetLoginSubmitLoading(loginButton, loginLabel, loginSpinner, loginEmailEntry, loginPasswordEntry, isLoading: true);
                try
                {
                    var result = await _apiClient.SignInAsync(loginEmailEntry.Text ?? string.Empty, loginPasswordEntry.Text ?? string.Empty);
                    await FinishAuthenticationAsync(result);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message, isError: true);
                }
                finally
                {
                    SetLoginSubmitLoading(loginButton, loginLabel, loginSpinner, loginEmailEntry, loginPasswordEntry, isLoading: false);
                }
            };
            loginButton.GestureRecognizers.Add(loginTap);
            var googleTap = new TapGestureRecognizer();
            googleTap.Tapped += async (_, _) =>
            {
                if (_isAuthRequestInFlight)
                {
                    return;
                }

                SetGoogleSubmitLoading(googleButton, googleLabel, googleSpinner, loginEmailEntry, loginPasswordEntry, loginButton, isLoading: true);
                try
                {
                    WebAuthenticatorResult result;
                    try
                    {
                        result = await WebAuthenticator.Default.AuthenticateAsync(
                            _apiClient.BuildGoogleSignInStartUri(),
                            new Uri(MobileApiClient.GoogleCallbackUrl));
                    }
                    catch (OperationCanceledException)
                    {
                        SetStatus(null);
                        return;
                    }

                    if (result.Properties.TryGetValue("error", out var errorMessage) &&
                        !string.IsNullOrWhiteSpace(errorMessage))
                    {
                        SetStatus(errorMessage, isError: true);
                        return;
                    }

                    if (!result.Properties.TryGetValue("token", out var token) ||
                        string.IsNullOrWhiteSpace(token))
                    {
                        SetStatus("Google-aanmelding kon nie bevestig word nie. Probeer asseblief weer.", isError: true);
                        return;
                    }

                    var signInResult = await _apiClient.CompleteGoogleSignInAsync(token,
                        marketingConsent: false);
                    await FinishAuthenticationAsync(signInResult);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message, isError: true);
                }
                finally
                {
                    SetGoogleSubmitLoading(googleButton, googleLabel, googleSpinner, loginEmailEntry, loginPasswordEntry, loginButton, isLoading: false);
                }
            };
            googleButton.GestureRecognizers.Add(googleTap);

#if IOS
            appleButton.Pressed += async (_, _) =>
            {
                if (_isAuthRequestInFlight)
                {
                    return;
                }

                _isAuthRequestInFlight = true;
                appleButton.IsEnabled = false;
                googleButton.IsEnabled = false;
                loginButton.IsEnabled = false;
                try
                {
                    var result = await _appleSignInService.SignInAsync();
                    if (result.IsCancelled)
                    {
                        SetStatus(null);
                        return;
                    }

                    if (!result.IsSuccess ||
                        string.IsNullOrWhiteSpace(result.IdentityToken) ||
                        string.IsNullOrWhiteSpace(result.Nonce))
                    {
                        SetStatus(result.ErrorMessage ?? "Apple aanmelding kon nie bevestig word nie. Probeer asseblief weer.", isError: true);
                        return;
                    }

                    var signInResult = await _apiClient.CompleteAppleSignInAsync(
                        result.IdentityToken,
                        result.Nonce,
                        result.FirstName,
                        result.LastName,
                        result.DisplayName,
                        marketingConsent: false);
                    await FinishAuthenticationAsync(signInResult);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message, isError: true);
                }
                finally
                {
                    _isAuthRequestInFlight = false;
                    appleButton.IsEnabled = true;
                    googleButton.IsEnabled = true;
                    loginButton.IsEnabled = true;
                }
            };
#endif

            if (isSignup)
            {
                var methods = new VerticalStackLayout { Spacing = 8 };
                methods.Children.Add(googleButton);
#if IOS
                methods.Children.Add(appleButton);
#endif
                var emailButton = new Button
                {
                    AutomationId = "signup-email-choice",
                    BackgroundColor = Colors.Transparent,
                    BorderWidth = 0, Padding = 0,
                    CornerRadius = 8, MinimumHeightRequest = 48
                };
                SemanticProperties.SetDescription(emailButton, "Gaan voort met e-pos");
                emailButton.Clicked += (_, _) => ShowSignupEmailForm(true);
                methods.Children.Add(new Border
                {
                    BackgroundColor = Colors.White, Stroke = Color.FromArgb("#C3CBD0"),
                    StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 8 },
                    Content = new Grid
                    {
                        Children =
                        {
                            BuildSignupProviderRow(new Image
                            {
                                Source = new FontImageSource
                                {
                                    Glyph = "\uf0e0", FontFamily = "FontAwesomeSolid",
                                    Color = Color.FromArgb("#173F4F"), Size = 18
                                }
                            }, new Label { Text = "Gaan voort met e-pos" }),
                            emailButton
                        }
                    }
                });
                _signupMethods = methods;
                formContent.Children.Add(methods);
            }
            else
            {
#if IOS
                formContent.Children.Add(appleButton);
#endif
                formContent.Children.Add(googleButton);
                formContent.Children.Add(BuildAuthDivider("of"));
            }
            if (!isSignup)
            {
                formContent.Children.Add(BuildField(loginEmailEntry));
                formContent.Children.Add(BuildField(loginPasswordEntry));
                var forgotPassword = new Button
                {
                    Text = "Wagwoord vergeet?",
                    AutomationId = "signin-forgot-password",
                    BackgroundColor = Colors.Transparent,
                    TextColor = Color.FromArgb("#146D69"),
                    HorizontalOptions = LayoutOptions.End,
                    MinimumHeightRequest = 44,
                    Padding = new Thickness(8, 0)
                };
                forgotPassword.Clicked += async (_, _) => await RequestPasswordResetAsync(loginEmailEntry, formContent);
                formContent.Children.Add(forgotPassword);
                formContent.Children.Add(loginButton);
                formContent.Children.Add(BuildModeSwitchLink(
                    "Nog nie 'n rekening nie?",
                    "Skep rekening",
                    AuthPanelMode.SignUp));
                _authPanelContentHost.Content = formContent;
                return;
            }
        }

        if (_authPanelMode == AuthPanelMode.SignUp)
        {
            var signupFirstNameEntry = CreateEntry("Naam");
            var signupLastNameEntry = CreateEntry("Van");
            var signupDisplayNameEntry = CreateEntry("Vertoonnaam");
            var signupEmailEntry = CreateEntry("E-pos", Keyboard.Email);
            var signupPasswordEntry = CreateEntry("Wagwoord", isPassword: true);
            var signupButton = new Button
            {
                Text = "Skep rekening",
                AutomationId = "signup-submit",
                IsVisible = false,
                BackgroundColor = Color.FromArgb("#00865D"),
                TextColor = Colors.White,
                FontFamily = "PoppinsSemiBold", FontSize = 20,
                CornerRadius = 16,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 54
            };
            signupButton.Clicked += async (_, _) =>
            {
                try
                {
                    var result = await _apiClient.SignUpAsync(
                        signupFirstNameEntry.Text ?? string.Empty,
                        signupLastNameEntry.Text ?? string.Empty,
                        signupDisplayNameEntry.Text ?? string.Empty,
                        signupEmailEntry.Text ?? string.Empty,
                        string.Empty,
                        signupPasswordEntry.Text ?? string.Empty,
                        marketingConsent: emailConsent.IsChecked);
                    await FinishAuthenticationAsync(result);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message, isError: true);
                }
            };

            var emailForm = new VerticalStackLayout { Spacing = 8, IsVisible = false };
            emailForm.Children.Add(BuildSignupField(signupFirstNameEntry));
            emailForm.Children.Add(BuildSignupField(signupLastNameEntry));
            emailForm.Children.Add(BuildSignupField(signupDisplayNameEntry));
            emailForm.Children.Add(BuildSignupField(signupEmailEntry));
            emailForm.Children.Add(BuildSignupField(signupPasswordEntry));
            emailForm.Children.Add(emailConsentRow);
            _signupEmailForm = emailForm;
            _signupSubmitButton = signupButton;
            formContent.Children.Add(emailForm);
            formContent.Children.Add(signupButton);
            var signInLink = new Button
            {
                Text = "Ek het reeds 'n rekening", AutomationId = "signup-signin",
                BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#275A66"),
                FontFamily = "Poppins", FontSize = 13, Padding = 0,
                MinimumHeightRequest = 44
            };
            signInLink.Clicked += (_, _) => SetAuthPanelMode(AuthPanelMode.SignIn);
            formContent.Children.Add(signInLink);
        }

        _authPanelContentHost.Content = formContent;
    }

    private async Task RequestPasswordResetAsync(MauiEntry emailEntry, Layout form)
    {
        if (_isAuthRequestInFlight)
        {
            return;
        }

        _isAuthRequestInFlight = true;
        try
        {
            var email = await DisplayPromptAsync("Herstel jou wagwoord",
                "Na watter e-posadres moet ons die herstelskakel stuur?",
                accept: "Stuur skakel", cancel: "Kanselleer", keyboard: Keyboard.Email,
                initialValue: emailEntry.Text?.Trim() ?? string.Empty);
            if (email is null)
            {
                return;
            }

            email = email.Trim();
            emailEntry.Text = email;
            if (email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out var address) ||
                !string.Equals(address.Address, email, StringComparison.Ordinal))
            {
                SetStatus("Gebruik asseblief 'n geldige e-posadres.", isError: true);
                return;
            }

            form.IsEnabled = false;
            SetStatus("Ons vra jou herstelskakel aan…");
            SetStatus(await _apiClient.RequestPasswordResetAsync(email));
        }
        catch (Exception)
        {
            SetStatus("Kon nie die herstelskakel aanvra nie. Probeer asseblief later weer.", isError: true);
        }
        finally
        {
            form.IsEnabled = true;
            _isAuthRequestInFlight = false;
        }
    }

    private void DetachStatusLabel()
    {
        if (_statusLabel.Parent is Layout parentLayout)
        {
            parentLayout.Remove(_statusLabel);
        }
        else if (_statusLabel.Parent is ContentView parentContent && parentContent.Content == _statusLabel)
        {
            parentContent.Content = null;
        }
    }

    public void ShowSignIn() => SetAuthPanelMode(AuthPanelMode.SignIn);

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("signIn", out var signIn) && signIn is true) ShowSignIn();
        if (query.TryGetValue("signup", out var signup) && signup is true)
        {
            IsFullAccessSignup = true;
            SetAuthPanelMode(AuthPanelMode.SignUp);
        }
    }

    private void SetAuthPanelMode(AuthPanelMode mode)
    {
        _authPanelMode = mode;
        _isSignupEmailSelected = false;
        UpdateSystemBackHandling();
        if (_authHero is not null)
        {
            _authHero.IsVisible = _authPanelMode == AuthPanelMode.Landing;
        }

        SetStatus(null);
        UpdateAuthPanelTopSpacer();
        UpdateAuthPanelChrome();
        RenderAuthFormContent();
    }

    private void UpdateAuthPanelChrome()
    {
        var metrics = GetLandingLayoutMetrics();
        var isSignup = _authPanelMode == AuthPanelMode.SignUp;
        if (_signupBackground is not null)
        {
            _signupBackground.IsVisible = isSignup && !_sessionState.Current.IsSignedIn;
        }
        if (_authPanelFrame is not null)
        {
            _authPanelFrame.Margin = _authPanelMode == AuthPanelMode.Landing
                ? metrics.PanelMargin
                : new Thickness(18, 0, 18, 18);
            ApplyAuthPanelFrameLayout();
        }

        if (_authPanelContentHost is not null)
        {
            _authPanelContentHost.Padding = _authPanelMode == AuthPanelMode.Landing
                ? metrics.PanelPadding
                : isSignup ? new Thickness(24, 16, 24, 16) : new Thickness(26, 24, 26, 28);
        }

        if (_authPanelBackground is not null)
        {
            _authPanelBackground.BackgroundColor = _authPanelMode == AuthPanelMode.Landing
                ? Colors.Transparent
                : Color.FromArgb("#FFF7E8");
            _authPanelBackground.Background = isSignup
                ? new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb("#F5EDDF"), 0),
                        new GradientStop(Color.FromArgb("#F5F8F7"), 1)
                    }
                }
                : new SolidColorBrush(_authPanelBackground.BackgroundColor);
            _authPanelBackground.Stroke = isSignup ? Color.FromArgb("#E3E6DD") : Colors.Transparent;
            _authPanelBackground.StrokeThickness = isSignup ? 1 : 0;
            _authPanelBackground.StrokeShape = new RoundRectangle
            {
                CornerRadius = _authPanelMode == AuthPanelMode.Landing ? 0 : isSignup ? 22 : 34
            };
        }
    }

    private void ApplyLandingLayoutMetrics()
    {
        var metrics = GetLandingLayoutMetrics();
        if (_authHeroStack is not null)
        {
            _authHeroStack.Padding = metrics.HeroPadding;
            _authHeroStack.Spacing = metrics.HeroSpacing;
            MobileResponsiveLayout.ApplyCenteredContent(_authHeroStack, Width, 760);
        }

        if (_authLogoImage is not null)
        {
            _authLogoImage.HeightRequest = metrics.LogoHeight;
            _authLogoImage.Margin = metrics.LogoMargin;
        }

        if (_authWelcomeLabel is not null)
        {
            _authWelcomeLabel.FontSize = metrics.TitleFontSize;
            _authWelcomeLabel.Margin = metrics.TitleMargin;
            if (_authWelcomeLabel.FormattedText?.Spans.Count > 1)
            {
                _authWelcomeLabel.FormattedText.Spans[1].FontSize = metrics.TitleSublineFontSize;
            }
        }

        if (_authIntroLabel is not null)
        {
            _authIntroLabel.FontSize = metrics.IntroFontSize;
            _authIntroLabel.Margin = metrics.IntroMargin;
        }

        if (_authTaglineLabel is not null)
        {
            _authTaglineLabel.FontSize = metrics.TaglineFontSize;
            _authTaglineLabel.Margin = metrics.TaglineMargin;
        }

        if (_authCharacterImage is not null)
        {
            _authCharacterImage.HeightRequest = metrics.CharacterHeight;
            _authCharacterImage.Margin = metrics.CharacterMargin;
        }

        UpdateAuthPanelChrome();
    }

    private void ApplyAuthPanelFrameLayout()
    {
        if (_authPanelFrame is null)
        {
            return;
        }

        if (_authPanelMode == AuthPanelMode.SignUp)
        {
            var signupWidth = Math.Min(466, Math.Max(0, MobileResponsiveLayout.ResolveWidth(Width) - 36));
            _authPanelFrame.WidthRequest = signupWidth;
            _authPanelFrame.MaximumWidthRequest = signupWidth;
            _authPanelFrame.HorizontalOptions = LayoutOptions.Center;
            return;
        }

        if (MobileResponsiveLayout.IsWide(Width))
        {
            _authPanelFrame.WidthRequest = -1;
        }
        MobileResponsiveLayout.ApplyCenteredContent(_authPanelFrame, Width, 720);

        if (_authPanelMode != AuthPanelMode.Landing || MobileResponsiveLayout.IsWide(Width))
        {
            return;
        }

        var fullLandingWidth = Math.Max(320, MobileResponsiveLayout.ResolveWidth(Width) - 36);
        var landingControlWidth = Math.Clamp(fullLandingWidth * 0.7, 240, 360);
        _authPanelFrame.WidthRequest = landingControlWidth;
        _authPanelFrame.MaximumWidthRequest = landingControlWidth;
        _authPanelFrame.HorizontalOptions = LayoutOptions.Center;
    }

    private LandingLayoutMetrics GetLandingLayoutMetrics()
    {
        var height = Height > 0
            ? Height
            : DeviceDisplay.MainDisplayInfo.Height / DeviceDisplay.MainDisplayInfo.Density;
        var compact = height < 740;
        var tight = height < 680;

        return new LandingLayoutMetrics(
            HeroPadding: new Thickness(16, Math.Clamp(height * (tight ? 0.14 : compact ? 0.16 : 0.17), 92, 168), 16, 0),
            HeroSpacing: tight ? -3 : -2,
            LogoHeight: Math.Clamp(height * (tight ? 0.17 : 0.2), 124, 194),
            LogoMargin: new Thickness(-24, tight ? -16 : -18, -24, tight ? 6 : 10),
            TitleFontSize: Math.Clamp(height * (tight ? 0.0217 : 0.0238), 15, 22),
            TitleSublineFontSize: Math.Clamp(height * (tight ? 0.0231 : 0.0259), 16, 24),
            TitleMargin: new Thickness(0, tight ? 2 : 6, 0, 0),
            IntroFontSize: Math.Clamp(height * 0.019, 14, 18),
            IntroMargin: new Thickness(0, tight ? 7 : 9, 0, 0),
            TaglineFontSize: Math.Clamp(height * 0.018, 14, 18),
            TaglineMargin: new Thickness(0, tight ? 2 : 4, 0, 0),
            CharacterHeight: Math.Clamp(height * (tight ? 0.085 : 0.105), 64, 112),
            CharacterMargin: new Thickness(0, 0, 0, tight ? -4 : -6),
            PanelMargin: new Thickness(tight ? 50 : 54, tight ? 18 : compact ? 24 : 30, tight ? 50 : 54, tight ? 18 : 28),
            PanelPadding: new Thickness(0),
            PanelContentSpacing: tight ? 9 : 11,
            ModeButtonHeight: tight ? 44 : compact ? 44 : 48,
            ModeButtonFontSize: tight ? 15 : compact ? 16 : 18,
            ModeButtonPadding: new Thickness(tight ? 10 : 13, tight ? 6 : 7),
            ModeIconSize: tight ? 38 : compact ? 42 : 46,
            ModeIconColumnWidth: tight ? 42 : compact ? 46 : 48,
            SeparatorMargin: new Thickness(16, tight ? 3 : compact ? 5 : 8),
            PanelInfoFontSize: tight ? 13 : compact ? 14 : 15);
    }

    private void UpdateAuthPanelTopSpacer()
    {
        if (_authPanelMode == AuthPanelMode.Landing)
        {
            _authPanelTopSpacer.IsVisible = false;
            _authPanelTopSpacer.HeightRequest = 0;
            return;
        }

        // Use the laid-out form and viewport, including keyboard/playback reductions.
        // A fixed height estimate adds unnecessary overflow as signup fields change.
        var viewportHeight = _accountScrollView?.Height ?? 0;
        var panelHeight = _authPanelFrame?.Height ?? 0;
        var panelMargin = _authPanelFrame?.Margin ?? Thickness.Zero;
        var remainingHeight = viewportHeight - panelHeight - panelMargin.VerticalThickness;
        var topInset = Math.Max(_authPanelMode == AuthPanelMode.SignUp ? 64 : 24, Math.Floor(remainingHeight / 2));

        _authPanelTopSpacer.IsVisible = true;
        if (Math.Abs(_authPanelTopSpacer.HeightRequest - topInset) > 0.5)
        {
            _authPanelTopSpacer.HeightRequest = topInset;
        }
    }

    private void ShowSignupEmailForm(bool showEmail)
    {
        if (_isAuthRequestInFlight || _signupMethods is null || _signupEmailForm is null)
        {
            return;
        }

        // Toggle the existing views so returning to the choices preserves entered details.
        _isSignupEmailSelected = showEmail;
        _signupMethods.IsVisible = !showEmail;
        _signupEmailForm.IsVisible = showEmail;
        if (_signupSubmitButton is not null)
        {
            _signupSubmitButton.IsVisible = showEmail;
        }
        SetStatus(null);
        Dispatcher.Dispatch(UpdateAuthPanelTopSpacer);
    }

    private View BuildSignupHeader()
    {
        var hero = new VerticalStackLayout
        {
            Spacing = 0,
            Children =
            {
                new Image
                {
                    Source = "signup_oortjies.png", Aspect = Aspect.AspectFit,
                    HeightRequest = 138, HorizontalOptions = LayoutOptions.Center,
                    InputTransparent = true
                },
                new Image
                {
                    Source = "signup_logo.png", Aspect = Aspect.AspectFit,
                    HeightRequest = 104, MaximumWidthRequest = 264,
                    HorizontalOptions = LayoutOptions.Fill, Margin = new Thickness(0, -4, 0, -4)
                },
                new Label
                {
                    Text = "Skep jou gratis rekening\nen begin luister",
                    FontFamily = "Poppins", FontSize = 21,
                    TextColor = Color.FromArgb("#173F4F"),
                    HorizontalTextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 6)
                }
            }
        };
        var back = new Button
        {
            AutomationId = "auth-back", Text = "‹", FontSize = 28,
            TextColor = Color.FromArgb("#45616A"), BackgroundColor = Colors.Transparent,
            Padding = 0, WidthRequest = 44, HeightRequest = 44,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(-12, -8, 0, 0)
        };
        SemanticProperties.SetDescription(back, "Terug");
        back.Clicked += (_, _) => TryReturnToAuthLanding();
        return new Grid { Children = { hero, back } };
    }

    private static View BuildSignupField(MauiEntry entry)
    {
        entry.FontFamily = "Poppins";
        entry.FontSize = 16;
        entry.TextColor = Color.FromArgb("#173F4F");
        entry.PlaceholderColor = Color.FromArgb("#7B8890");
        return new Border
        {
            BackgroundColor = Colors.White, Stroke = Color.FromArgb("#C3CBD0"),
            StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 7 },
            Padding = new Thickness(10, 0), Content = entry
        };
    }

    private View BuildAuthPanelHeader(string text)
    {
        var backIcon = new GraphicsView
        {
            Drawable = new BackChevronDrawable(),
            WidthRequest = 38,
            HeightRequest = 38,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        var backDecoration = new Border
        {
            BackgroundColor = Color.FromArgb("#FFF7E8"),
            Stroke = Color.FromArgb("#E8DEC8"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            WidthRequest = 38,
            HeightRequest = 38,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true,
            Content = backIcon
        };
        // Use a native hit target; nested decorative views can swallow border gestures.
        var backHitTarget = new Button
        {
            AutomationId = "auth-back",
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            Padding = 0,
            WidthRequest = 44,
            HeightRequest = 44
        };
        SemanticProperties.SetDescription(backHitTarget, "Terug na welkomskerm");
        backHitTarget.Clicked += (_, _) => TryReturnToAuthLanding();
        var backButton = new Grid
        {
            WidthRequest = 44,
            HeightRequest = 44,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            Children = { backDecoration, backHitTarget }
        };

        var heading = new Label
        {
            Text = text,
            FontSize = 25,
            FontAttributes = FontAttributes.Bold,
            FontFamily = "serif",
            TextColor = Color.FromArgb("#243238"),
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };

        Grid.SetColumn(backButton, 0);
        Grid.SetColumn(heading, 1);

        return new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = 44 },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = 44 }
            },
            Children =
            {
                backButton,
                heading
            }
        };
    }

    private sealed class BackChevronDrawable : Microsoft.Maui.Graphics.IDrawable
    {
        public void Draw(Microsoft.Maui.Graphics.ICanvas canvas, Microsoft.Maui.Graphics.RectF dirtyRect)
        {
            canvas.StrokeColor = Color.FromArgb("#243238");
            canvas.StrokeSize = 4;
            canvas.StrokeLineCap = Microsoft.Maui.Graphics.LineCap.Round;
            canvas.StrokeLineJoin = Microsoft.Maui.Graphics.LineJoin.Round;

            canvas.DrawLine(21.5f, 12.5f, 15.5f, 19f);
            canvas.DrawLine(15.5f, 19f, 21.5f, 25.5f);
        }
    }

    private View BuildModeSwitchLink(string prompt, string action, AuthPanelMode mode)
    {
        var label = new Label
        {
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = Color.FromArgb("#5F5F5F"),
            FontSize = 14,
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = $"{prompt} " },
                    new Span
                    {
                        Text = action,
                        TextColor = Color.FromArgb("#146D69"),
                        FontAttributes = FontAttributes.Bold
                    }
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => SetAuthPanelMode(mode);
        label.GestureRecognizers.Add(tap);
        return label;
    }

    private static Grid BuildSignupProviderRow(View icon, Label label)
    {
        const double iconSize = 20;
        const double labelOffset = 58;
        // On iOS, bring the icons closer to the labels to match the native Apple icon's center.
        var iconGap = DeviceInfo.Platform == DevicePlatform.iOS ? 3 : 10;
        icon.WidthRequest = iconSize;
        icon.HeightRequest = iconSize;
        icon.VerticalOptions = LayoutOptions.Center;
        label.FontFamily = "Poppins";
        label.FontSize = 14;
        label.TextColor = Color.FromArgb("#173F4F");
        label.HorizontalTextAlignment = TextAlignment.Start;
        label.VerticalTextAlignment = TextAlignment.Center;
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(label, 1);
        var row = new Grid
        {
            WidthRequest = 244, MaximumWidthRequest = 244,
            HorizontalOptions = LayoutOptions.Center,
            Padding = new Thickness(labelOffset - iconSize - iconGap, 0, 0, 0),
            ColumnSpacing = iconGap,
            ColumnDefinitions = { new ColumnDefinition(iconSize), new ColumnDefinition(GridLength.Star) },
            Children = { icon, label }, InputTransparent = true
        };
        AutomationProperties.SetIsInAccessibleTree(row, false);
        return row;
    }

    private static Border BuildGoogleSignInButton(out Label label, out ActivityIndicator spinner, bool isSignup = false)
    {
        var googleIcon = new Image
        {
            Source = ImageSource.FromFile("google_logo.png"),
            WidthRequest = 24,
            HeightRequest = 24,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        label = new Label
        {
            Text = isSignup ? "Gaan voort met Google" : "Teken in met Google",
            TextColor = Color.FromArgb("#3C4043"),
            FontAttributes = isSignup ? FontAttributes.None : FontAttributes.Bold,
            FontFamily = isSignup ? "Poppins" : null,
            FontSize = isSignup ? 14 : 18,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            InputTransparent = true
        };
        spinner = new ActivityIndicator
        {
            Color = Color.FromArgb("#3C4043"),
            WidthRequest = 22,
            HeightRequest = 22,
            IsRunning = false,
            IsVisible = false,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };

        Grid.SetColumn(googleIcon, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(spinner, 2);
        View content;
        if (isSignup)
        {
            Grid.SetColumn(spinner, 0);
            spinner.HorizontalOptions = LayoutOptions.End;
            spinner.Margin = new Thickness(0, 0, 12, 0);
            content = new Grid { Children = { BuildSignupProviderRow(googleIcon, label), spinner } };
        }
        else
        {
            content = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = 42 },
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = 42 }
                },
                Children = { googleIcon, label, spinner }, InputTransparent = true
            };
        }

        return new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Color.FromArgb("#DADCE0"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = isSignup ? 8 : 18 },
            HeightRequest = isSignup ? 48 : 58,
            Padding = new Thickness(isSignup ? 0 : 18, 0),
            Shadow = new Shadow
            {
                Brush = Brush.Black,
                Offset = new Point(0, 2),
                Radius = 5,
                Opacity = isSignup ? 0 : 0.18f
            },
            Content = content
        };
    }

    private static View BuildAuthDivider(string text)
    {
        var leftLine = new BoxView
        {
            HeightRequest = 1,
            Color = Color.FromArgb("#E8DEC8"),
            VerticalOptions = LayoutOptions.Center
        };
        var label = new Label
        {
            Text = text,
            TextColor = Color.FromArgb("#7C817C"),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };
        var rightLine = new BoxView
        {
            HeightRequest = 1,
            Color = Color.FromArgb("#E8DEC8"),
            VerticalOptions = LayoutOptions.Center
        };

        Grid.SetColumn(leftLine, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(rightLine, 2);

        return new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 10,
            Children =
            {
                leftLine,
                label,
                rightLine
            }
        };
    }

    private sealed record LandingLayoutMetrics(
        Thickness HeroPadding,
        double HeroSpacing,
        double LogoHeight,
        Thickness LogoMargin,
        double TitleFontSize,
        double TitleSublineFontSize,
        Thickness TitleMargin,
        double IntroFontSize,
        Thickness IntroMargin,
        double TaglineFontSize,
        Thickness TaglineMargin,
        double CharacterHeight,
        Thickness CharacterMargin,
        Thickness PanelMargin,
        Thickness PanelPadding,
        double PanelContentSpacing,
        double ModeButtonHeight,
        double ModeButtonFontSize,
        Thickness ModeButtonPadding,
        double ModeIconSize,
        double ModeIconColumnWidth,
        Thickness SeparatorMargin,
        double PanelInfoFontSize);

    private void SetLoginSubmitLoading(
        Border button,
        Label label,
        ActivityIndicator spinner,
        MauiEntry emailEntry,
        MauiEntry passwordEntry,
        bool isLoading)
    {
        _isAuthRequestInFlight = isLoading;
        button.Opacity = isLoading ? 0.82 : 1;
        label.Text = isLoading ? "Teken in..." : "Teken in";
        spinner.IsVisible = isLoading;
        spinner.IsRunning = isLoading;
        emailEntry.IsEnabled = !isLoading;
        passwordEntry.IsEnabled = !isLoading;
    }

    private void SetGoogleSubmitLoading(
        Border googleButton,
        Label googleLabel,
        ActivityIndicator googleSpinner,
        MauiEntry emailEntry,
        MauiEntry passwordEntry,
        Border loginButton,
        bool isLoading)
    {
        _isAuthRequestInFlight = isLoading;
        googleButton.Opacity = isLoading ? 0.82 : 1;
        googleLabel.Text = isLoading ? "Koppel met Google..."
            : _authPanelMode == AuthPanelMode.SignUp ? "Gaan voort met Google" : "Teken in met Google";
        googleSpinner.IsVisible = isLoading;
        googleSpinner.IsRunning = isLoading;
        emailEntry.IsEnabled = !isLoading;
        passwordEntry.IsEnabled = !isLoading;
        loginButton.IsEnabled = !isLoading;
    }

    private static MauiEntry CreateEntry(string placeholder, Keyboard? keyboard = null, bool isPassword = false)
    {
        var entry = new MauiEntry
        {
            Placeholder = placeholder,
            Keyboard = keyboard ?? Keyboard.Default,
            IsPassword = isPassword
        };
        ConfigureEntry(entry);
        return entry;
    }

    private static void ConfigureEntry(MauiEntry entry)
    {
        entry.BackgroundColor = Colors.Transparent;
        entry.TextColor = Color.FromArgb("#243238");
        entry.PlaceholderColor = Color.FromArgb("#7C817C");
        entry.HeightRequest = 48;
    }

    private static View BuildField(MauiEntry entry) =>
        new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Color.FromArgb("#E8DEC8"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            Padding = new Thickness(14, 0),
            Content = entry
        };

    private async Task RefreshSessionAsync(string? message = null)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _apiClient.GetSessionAsync(timeout.Token);
            ApplySessionState();
            SetStatus(message ?? (_sessionState.Current.IsSignedIn ? "Jy is ingeteken." : null));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    private async Task FinishAuthenticationAsync((bool IsSuccess, string Message) result)
    {
        ApplySessionState();
        if (!result.IsSuccess || !_sessionState.Current.IsSignedIn)
        {
            SetStatus("Kon nie jou aanmeldsessie bevestig nie. Teken asseblief weer in.", isError: true);
            return;
        }

        SetStatus(result.Message);

        await _push.OfferAfterSignInAsync(_sessionState.Current.Email);
        await OpenPostAuthenticationDestinationAsync();
    }

    private async Task OpenPostAuthenticationDestinationAsync()
    {
        if (!_sessionState.Current.IsSignedIn || _sessionState.Current.RequiresAvatarSelection ||
            (IsFullAccessSignup && !_sessionState.Current.HasPaidSubscription))
        {
            return;
        }

        if (ReturnUrl == "/my-stories")
        {
            await Shell.Current.GoToAsync(nameof(MyStoriesPage), animate: true);
            return;
        }

        var hasStoryReturnPath = PageHelpers.TryParseStoryReturnPath(ReturnUrl, out var source, out var slug);
        if (!_sessionState.Current.HasPaidSubscription)
        {
            var plansRoute = hasStoryReturnPath
                ? $"{nameof(PlansPage)}?returnUrl={Uri.EscapeDataString(ReturnUrl!)}"
                : nameof(PlansPage);
            await Shell.Current.GoToAsync(plansRoute, animate: true);
            return;
        }

        if (hasStoryReturnPath)
        {
            try
            {
                var detail = await _apiClient.GetStoryAsync(slug, source);
                if (detail is not null && !detail.RequiresSubscription &&
                    PageHelpers.TryBuildStoryDetailRoute(ReturnUrl, out var storyRoute))
                {
                    await Shell.Current.GoToAsync(storyRoute, animate: true);
                    return;
                }
                if (detail?.RequiresSubscription == true)
                    await DisplayAlertAsync("Jou intekening", "Hierdie storie is nie by jou huidige plan ingesluit nie.", "Reg so");
            }
            catch
            {
                // Failure to load a story is not evidence that a paid user needs to buy again.
            }
        }
        await Shell.Current.GoToAsync("//Luister", animate: true);
    }

    private void SetStatus(string? message, bool isError = false)
    {
        _statusLabel.Text = message ?? string.Empty;
        _statusLabel.IsVisible = !string.IsNullOrWhiteSpace(message);
        _statusLabel.TextColor = isError ? Color.FromArgb("#B42318") : Color.FromArgb("#5F5F5F");
    }

    private void ApplySessionState()
    {
        var session = _sessionState.Current;
        if (_signupBackground is not null)
        {
            _signupBackground.IsVisible = !session.IsSignedIn && _authPanelMode == AuthPanelMode.SignUp;
        }
#if ANDROID
        if (_authBackCallback is not null)
        {
            _authBackCallback.Enabled = !session.IsSignedIn && _authPanelMode != AuthPanelMode.Landing;
        }
#endif

        _signedInState.Children.Clear();
        if (session.IsSignedIn)
        {
            _signedInState.IsVisible = true;
            _signedOutState.IsVisible = false;

            var logoutButton = new Button
            {
                Text = "Teken uit",
                BackgroundColor = Color.FromArgb("#222222"),
                TextColor = Colors.White
            };
            logoutButton.Clicked += async (_, _) =>
            {
                await _apiClient.SignOutAsync();
                await RefreshSessionAsync("Jy is nou afgeteken.");
            };

            var plansButton = new Button
            {
                Text = session.HasPaidSubscription ? "Gaan na stories" : "Sien opsies",
                BackgroundColor = Color.FromArgb("#146D69"),
                TextColor = Colors.White,
                FontAttributes = FontAttributes.Bold,
                CornerRadius = 22,
                HeightRequest = 50
            };
            plansButton.Clicked += async (_, _) => await Shell.Current.GoToAsync(
                session.HasPaidSubscription ? "//Luister" : nameof(PlansPage), animate: true);

            _signedInState.Children.Add(MobileTopBar.Build(
                this,
                _apiClient,
                session,
                SignedInTopBarMargin,
                "back"));
            var signedInCard = new Border
            {
                BackgroundColor = Color.FromArgb("#FFF7E8"),
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 34 },
                Margin = new Thickness(18, 18, 18, 28),
                Padding = new Thickness(24),
                Content = new VerticalStackLayout
                {
                    Spacing = 16,
                    Children =
                    {
                        new Image
                        {
                            Source = "schink_logo_text.png",
                            HeightRequest = 58,
                            Aspect = Aspect.AspectFit,
                            HorizontalOptions = LayoutOptions.Center
                        },
                        new Label
                        {
                            Text = "Welkom terug",
                            FontSize = 32,
                            FontAttributes = FontAttributes.Bold,
                            FontFamily = "serif",
                            TextColor = Color.FromArgb("#243238"),
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        new Label
                        {
                            Text = session.DisplayName ?? session.Email ?? "Ingeteken",
                            FontSize = 16,
                            TextColor = Color.FromArgb("#5F5F5F"),
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        new Label
                        {
                            Text = session.HasPaidSubscription
                                ? "Jou betaalde luistertoegang is aktief."
                                : "Jy het tans gratis toegang.",
                            TextColor = Color.FromArgb("#5F5F5F"),
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        plansButton,
                        logoutButton
                    }
                }
            };
            MobileResponsiveLayout.ApplyCenteredContent(signedInCard, Width, 720);
            _signedInState.Children.Add(signedInCard);
        }
        else
        {
            if (_signedOutState.Children.Count == 0)
            {
                BuildSignedOutState();
            }

            _signedInState.IsVisible = false;
            _signedOutState.IsVisible = true;
        }
    }
}
