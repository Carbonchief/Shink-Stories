using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;
using Shink.Components;
using Shink.Components.Content;
using Shink.Services;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using System.Xml.Linq;

var deploymentRelease = Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString("D");
if (args is ["--deployment-id"])
{
    Console.WriteLine(deploymentRelease);
    return;
}

if (args is ["--verify-static-assets", var publishDirectory])
{
    try
    {
        PublishedStaticAssetValidator.Validate(publishDirectory);
        Console.WriteLine("Published static assets match their manifest.");
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
    {
        Console.Error.WriteLine($"Static asset verification failed: {exception.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

const string AuthSessionIdClaimType = "shink:session_id";
const string AdminRoleName = "admin";
const string GooglePkceCookieName = "shink.auth.google.pkce";
const string MobileGooglePkceCookieName = "shink.mobile.auth.google.pkce";
const string GooglePkceProtectorPurpose = "Shink.Auth.GooglePkce.v1";
const string MobileGoogleAuthTokenProtectorPurpose = "Shink.Mobile.Auth.GoogleToken.v1";
const string MobileGoogleCallbackUrl = "https://www.schink.co.za/mobile-auth/google/callback";
const string MobileGoogleCustomSchemeCallbackUrl = "schinkstories://auth/google";
const string MobileAppHeaderName = "X-Schink-Mobile-App";
const string MobileAppHeaderValue = "1";
const string EmailChangeStateProtectorPurpose = "Shink.Auth.EmailChange.v1";
const string LongLivedImageCacheControl = "public, max-age=2592000, stale-while-revalidate=86400";
const string LongLivedStaticCacheControl = "public, max-age=2592000, stale-while-revalidate=86400";
const string StoreDeliveryProductSlug = "pudo-locker-delivery";
const string StoreDeliveryProductName = "PUDO locker aflewering";
const decimal StoreDeliveryFeeZar = 80m;

var builder = WebApplication.CreateBuilder(args);
var postHogSettings = PostHogSettings.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(postHogSettings);
var postHogHostUrl = postHogSettings.HostUrl;
var authSessionBootstrapOptions = builder.Configuration.GetSection(AuthSessionOptions.SectionName).Get<AuthSessionOptions>() ?? new AuthSessionOptions();
var authSessionLifetimeDays = NormalizeSessionLifetimeDays(authSessionBootstrapOptions.SessionLifetimeDays);
var webSessionLifetime = TimeSpan.FromDays(NormalizeSessionLifetimeDays(authSessionBootstrapOptions.WebSessionLifetimeDays));
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
    [
        "application/javascript",
        "application/json",
        "application/manifest+json",
        "application/wasm",
        "image/svg+xml"
    ]);
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DetailedErrors = builder.Environment.IsDevelopment();
    });
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddMudServices(options =>
{
    options.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.TopRight;
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "shink.auth";
        options.LoginPath = "/teken-in";
        options.AccessDeniedPath = "/teken-in";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromDays(authSessionLifetimeDays);
        options.Events = new CookieAuthenticationEvents
        {
            OnCheckSlidingExpiration = context =>
            {
                if (IsWebsiteBrowserRequest(context.HttpContext) || IsPublicAssetRequest(context.HttpContext))
                {
                    context.ShouldRenew = false;
                }

                return Task.CompletedTask;
            },
            OnValidatePrincipal = async context =>
            {
                // Public files have no account-specific response or session activity.
                if (IsPublicAssetRequest(context.HttpContext))
                {
                    context.RejectPrincipal();
                    return;
                }

                if (!(context.Principal?.Identity?.IsAuthenticated ?? false))
                {
                    return;
                }

                var signedInEmail = context.Principal.FindFirst(ClaimTypes.Email)?.Value
                                   ?? context.Principal.Identity?.Name;
                var sessionIdValue = context.Principal.FindFirst(AuthSessionIdClaimType)?.Value;

                if (string.IsNullOrWhiteSpace(signedInEmail) ||
                    !Guid.TryParse(sessionIdValue, out var sessionId))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                var authSessionService = context.HttpContext.RequestServices.GetRequiredService<IAuthSessionService>();
                var now = DateTimeOffset.UtcNow;
                // A recently issued cookie needs validation only. Older 14-day tickets upgrade on first use.
                var renew = IsWebsiteBrowserRequest(context.HttpContext) &&
                    (context.Properties.IssuedUtc is not { } issued || now - issued >= TimeSpan.FromMinutes(1) ||
                     context.Properties.ExpiresUtc - context.Properties.IssuedUtc != webSessionLifetime);
                var validationState = await authSessionService.ValidateSessionAsync(
                    signedInEmail,
                    sessionId,
                    renew ? now + webSessionLifetime : null,
                    context.HttpContext.RequestAborted);

                if (renew && validationState == AuthSessionValidationState.Active)
                {
                    context.Properties.IssuedUtc = now;
                    context.Properties.ExpiresUtc = now + webSessionLifetime;
                    context.ShouldRenew = true;
                }
                if (validationState == AuthSessionValidationState.Inactive)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});
builder.Services.AddSingleton<IAudioAccessService, AudioAccessService>();
builder.Services.AddSingleton<IVideoAccessService, VideoAccessService>();
builder.Services.AddSingleton<IStoryMediaStorageService, CloudflareR2StoryMediaStorageService>();
builder.Services.AddSingleton<ISubscriberAvatarStorageService, CloudflareR2SubscriberAvatarStorageService>();
builder.Services.AddHttpClient<ISubscriberAvatarService, SupabaseSubscriberAvatarService>().WithSupabaseResponseCompression();
builder.Services.AddSingleton<IResourceDocumentStorageService, CloudflareR2ResourceDocumentStorageService>();
builder.Services.AddSingleton<IResourceDocumentPreviewService, ResourceDocumentPreviewService>();
builder.Services.AddSingleton<WordPressPasswordVerifier>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<UiErrorDiagnosticsStore>();
    builder.Services.AddSingleton<ILoggerProvider, UiErrorDiagnosticsLoggerProvider>();
}
builder.Services.AddSingleton<AppErrorLogQueue>();
builder.Services.AddSingleton<ILoggerProvider, SupabaseErrorLoggingProvider>();
builder.Services.AddHostedService<SupabaseErrorLogWorker>();
builder.Services.Configure<ResendOptions>(builder.Configuration.GetSection(ResendOptions.SectionName));
builder.Services.Configure<SupabaseOptions>(builder.Configuration.GetSection(SupabaseOptions.SectionName));
builder.Services.Configure<CloudflareR2Options>(builder.Configuration.GetSection(CloudflareR2Options.SectionName));
builder.Services.Configure<WordPressOptions>(builder.Configuration.GetSection(WordPressOptions.SectionName));
builder.Services.Configure<AuthSessionOptions>(builder.Configuration.GetSection(AuthSessionOptions.SectionName));
builder.Services.Configure<SiteOptions>(builder.Configuration.GetSection(SiteOptions.SectionName));
builder.Services.Configure<PayFastOptions>(builder.Configuration.GetSection(PayFastOptions.SectionName));
builder.Services.Configure<PaystackOptions>(builder.Configuration.GetSection(PaystackOptions.SectionName));
builder.Services.Configure<MobileStoreOptions>(builder.Configuration.GetSection(MobileStoreOptions.SectionName));
builder.Services.Configure<MobilePushOptions>(builder.Configuration.GetSection(MobilePushOptions.SectionName));
builder.Services.AddHttpClient<SupabaseMobilePushStore>(client => client.Timeout = TimeSpan.FromSeconds(10)).WithSupabaseResponseCompression();
builder.Services.AddHttpClient("mobile-push-provider", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<MobilePushSender>();
builder.Services.AddHostedService<MobilePushWorker>();
builder.Services.AddHttpClient("audio-origin", client =>
{
    // Audio responses can be long-lived streams. Keep timeout above default 100 seconds.
    client.Timeout = TimeSpan.FromMinutes(30);
});
builder.Services.AddHttpClient("supabase-error-logs").WithSupabaseResponseCompression();
builder.Services.AddHttpClient("supabase-content-versions", client => client.Timeout = TimeSpan.FromSeconds(3)).WithSupabaseResponseCompression();
builder.Services.AddSingleton<IPublicContentVersions, SupabasePublicContentVersions>();
builder.Services.AddTransient<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<IContactEmailService, ResendContactEmailService>();
builder.Services.AddHttpClient<ISupabaseAuthService, SupabaseAuthService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IAuthSessionService, SupabaseAuthSessionService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IStoryCatalogService, SupabaseStoryCatalogService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<IStoreProductCatalogService, SupabaseStoreProductCatalogService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
// Payfast subscription API paths contain the private agreement token.
builder.Services.AddHttpClient<PayFastCheckoutService>().RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<PaystackCheckoutService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<PaystackAuthorizationRetryBatchService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<ISubscriptionLedgerService, SupabaseSubscriptionLedgerService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<MobileStoreEntitlementService>();
builder.Services.AddHttpClient<StoreSubscriptionReconciliationService>().WithSupabaseResponseCompression();
builder.Services.AddHostedService<StoreSubscriptionReconciliationWorker>();
builder.Services.AddHttpClient<IStoreOrderService, SupabaseStoreOrderService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IStoreCustomerDetailsService, SupabaseStoreCustomerDetailsService>(client => client.Timeout = TimeSpan.FromSeconds(10)).WithSupabaseResponseCompression();
builder.Services.AddSingleton<StoreReceiptAccess>();
builder.Services.AddHttpClient<IStoreOrderNotificationService, ResendStoreOrderNotificationService>();
builder.Services.AddHttpClient<ISubscriptionNotificationEmailService, ResendSubscriptionNotificationEmailService>();
builder.Services.AddHttpClient<PromoGiftDeliveryService>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<ISubscriptionPaymentRecoveryEmailService, ResendSubscriptionPaymentRecoveryEmailService>();
builder.Services.AddHttpClient<ISchoolSeatNotificationEmailService, ResendSchoolSeatNotificationEmailService>();
builder.Services.AddHttpClient<IGratisSubscriberEmailSequenceService, ResendGratisSubscriberEmailSequenceService>();
builder.Services.AddHttpClient<IGratisAccountWelcomeSender, ResendSubscriptionNotificationEmailService>();
builder.Services.AddScoped<GratisSignupWelcomeEmailService>();
builder.Services.AddHttpClient<IAbandonedCartRecoveryService, SupabaseAbandonedCartRecoveryService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IStoryTrackingService, SupabaseStoryTrackingService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IEngagementTrackingService, SupabaseEngagementTrackingService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IStoryFavoriteService, SupabaseStoryFavoriteService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<ISubscriberPlaylistService, SupabaseSubscriberPlaylistService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IResourceCatalogService, SupabaseResourceCatalogService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<IAdminManagementService, SupabaseAdminManagementService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<PostHogAdminAnalytics>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<StoreCheckoutAnalytics>(client => client.Timeout = TimeSpan.FromSeconds(3))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<IReferralService, SupabaseReferralService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<ISchoolManagementService, SupabaseSchoolManagementService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IWordPressMigrationService, WordPressMigrationService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<IResourceDocumentPreviewBackfillService, SupabaseResourceDocumentPreviewBackfillService>().WithSupabaseResponseCompression();
builder.Services.AddHttpClient<ICharacterCatalogService, SupabaseCharacterService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<ICharacterAdminService, SupabaseCharacterService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<ICharacterTrackingService, SupabaseCharacterService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddSingleton<IBlogContentRenderer, BlogContentRenderer>();
builder.Services.AddHttpClient<IBlogCatalogService, SupabaseBlogService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<IBlogAdminService, SupabaseBlogService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddScoped<LandingPageContentValidator>();
builder.Services.AddHttpClient<ILandingPageAdminService, SupabaseLandingPageService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<ILandingPageCatalogService, SupabaseLandingPageService>().WithSupabaseResponseCompression().AddHttpMessageHandler<SupabasePublicContentCacheHandler>();
builder.Services.AddHttpClient<IUserNotificationService, SupabaseUserNotificationService>().WithSupabaseResponseCompression();
builder.Services.AddSingleton<IContactFormProtectionService, ContactFormProtectionService>();
if (builder.Configuration.GetValue("BackgroundJobs:Enabled", true))
{
    builder.Services.AddHostedService<NotificationPublicationWorker>();
    if (postHogSettings.IsConfigured)
    {
        builder.Services.AddHttpClient<StorePurchaseAnalytics>(client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddHostedService<StorePurchaseAnalyticsWorker>();
    }
    builder.Services.AddHostedService<PaystackAuthorizationSubscriptionBillingWorker>();
    builder.Services.AddHostedService<SubscriptionPaymentRecoveryWorker>();
    if (builder.Configuration.GetValue<bool>("PayFast:ReconcileRenewals"))
    {
        builder.Services.AddHostedService<PayFastRenewalWorker>();
    }
    builder.Services.AddHostedService<PaystackCardUpdateWorker>();
    builder.Services.AddHostedService<AdminOpsAlertDeliveryWorker>();
    builder.Services.AddHostedService<PromoGiftDeliveryWorker>();
    builder.Services.AddHostedService<AbandonedCartRecoveryCancellationWorker>();
}
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("audio-stream", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter(clientId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 180,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("video-stream", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"video:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 180,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("contact-submit", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"contact:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("auth-submit", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"auth:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 24,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("story-tracking", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"story:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 180,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("store-checkout", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"store:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.AddPolicy("store-address-autocomplete", httpContext =>
    {
        var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
        return RateLimitPartition.GetFixedWindowLimiter($"store-address:{clientId}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var app = builder.Build();
var cloudflareR2Options = app.Services.GetRequiredService<IOptions<CloudflareR2Options>>().Value;
LogCloudflareR2Configuration(app);
LogPostHogConfiguration(app, postHogSettings);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error/500", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseMiddleware<AuthRequestDiagnosticsMiddleware>();
app.UseStatusCodePagesWithReExecute("/error/{0}", createScopeForStatusCodePages: true);
var publicSite = app.Services.GetRequiredService<IOptions<SiteOptions>>().Value;
app.Use(async (context, next) =>
{
    var request = context.Request;
    var path = new PathString(request.Path.Value?.TrimEnd('/'));
    if (string.Equals(request.Host.Host, "schink.prioritybit.co.za", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(request.Host.Host, new Uri(publicSite.PublicBaseUrl).Host, StringComparison.OrdinalIgnoreCase)
        && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && (!path.HasValue || path == "/robots.txt" || path == "/sitemap.xml" || path == "/winkel" && !request.QueryString.HasValue
            || path.StartsWithSegments("/winkel/produk") || path.StartsWithSegments("/blog")
            || path.StartsWithSegments("/luister") || path.StartsWithSegments("/gratis")
            || path.StartsWithSegments("/veldtog") || path == "/meer-oor-ons" || path == "/resources"
            || path == "/karakters" || path == "/opsies" || path == "/skoolopsies"))
    {
        context.Response.Redirect(publicSite.PublicUrl(request.Path.ToUriComponent()) + request.QueryString, permanent: true);
        return;
    }

    await next();
});
app.UseHttpsRedirection();
app.UseResponseCompression();
app.Use((httpContext, next) =>
{
    CspConstants.GetOrCreateNonce(httpContext);
    return next(httpContext);
});
app.UseAuthentication();
app.UseAuthorization();

app.Use(async (httpContext, next) =>
{
    if (!IsAdminManagementPath(httpContext.Request.Path))
    {
        await next();
        return;
    }

    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";

    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        if (HttpMethods.IsGet(httpContext.Request.Method) ||
            HttpMethods.IsHead(httpContext.Request.Method))
        {
            var requestedPath = $"{httpContext.Request.Path}{httpContext.Request.QueryString}";
            var encodedReturnUrl = Uri.EscapeDataString(requestedPath);
            httpContext.Response.Redirect($"/teken-in?returnUrl={encodedReturnUrl}");
            return;
        }

        httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var adminManagementService = httpContext.RequestServices.GetRequiredService<IAdminManagementService>();
    var isAdmin = await adminManagementService.IsAdminAsync(signedInEmail, httpContext.RequestAborted);
    if (isAdmin)
    {
        await next();
        return;
    }

    if (httpContext.Request.Path.StartsWithSegments("/admin"))
    {
        httpContext.Response.Redirect("/");
        return;
    }

    httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
});

app.Use(async (httpContext, next) =>
{
    if (HttpMethods.IsGet(httpContext.Request.Method) &&
        httpContext.Request.Path == "/" &&
        (httpContext.User.Identity?.IsAuthenticated ?? false) &&
        !HasHomeOverrideQuery(httpContext.Request.Query))
    {
        httpContext.Response.Redirect("/luister");
        return;
    }

    await next();
});

app.Use(async (httpContext, next) =>
{
    if (HttpMethods.IsGet(httpContext.Request.Method) &&
        IsGratisPath(httpContext.Request.Path) &&
        (httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        var email = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                    ?? httpContext.User.Identity?.Name;
        var subscriptionLedgerService = httpContext.RequestServices.GetRequiredService<ISubscriptionLedgerService>();
        var hasPaidSubscription = await subscriptionLedgerService.HasActivePaidSubscriptionAsync(email, httpContext.RequestAborted);
        if (hasPaidSubscription)
        {
            var redirectPath = ResolveGratisRedirectPath(httpContext.Request.Path, httpContext.Request.QueryString);
            httpContext.Response.Redirect(redirectPath);
            return;
        }
    }

    await next();
});

app.Use(async (httpContext, next) =>
{
    if (HttpMethods.IsGet(httpContext.Request.Method) &&
        TryResolveStoryPathTarget(httpContext.Request.Path, out var source, out var slug))
    {
        if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
        {
            // Story pages now handle access gating in UI so users can see the lock popup.
            await next();
            return;
        }

        var storyCatalogService = httpContext.RequestServices.GetRequiredService<IStoryCatalogService>();
        var story = string.Equals(source, "gratis", StringComparison.OrdinalIgnoreCase)
            ? await storyCatalogService.FindFreeBySlugAsync(slug, httpContext.RequestAborted)
            : await storyCatalogService.FindLuisterBySlugAsync(slug, httpContext.RequestAborted);

        if (story is not null)
        {
            var requirement = StoryAccessPolicy.ResolveRequirement(source, story);
            var subscriptionLedgerService = httpContext.RequestServices.GetRequiredService<ISubscriptionLedgerService>();
            var email = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                        ?? httpContext.User.Identity?.Name;
            var hasAccess = await HasRequiredStoryAccessAsync(
                subscriptionLedgerService,
                email,
                requirement,
                httpContext.RequestAborted);

            if (!hasAccess)
            {
                // Story pages now handle access gating in UI so users can see the lock popup.
                await next();
                return;
            }
        }
    }

    await next();
});

app.Use(async (httpContext, next) =>
{
    httpContext.Response.OnStarting(() =>
    {
        var headers = httpContext.Response.Headers;
        var cspNonce = CspConstants.GetNonce(httpContext);
        var contentSecurityPolicy = BuildContentSecurityPolicy(httpContext.Request, app.Environment.IsDevelopment(), postHogHostUrl, cspNonce, cloudflareR2Options);

        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "SAMEORIGIN";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "accelerometer=(), autoplay=(self), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Content-Security-Policy"] = contentSecurityPolicy;
        return Task.CompletedTask;
    });

    await next();
});

app.Use(async (httpContext, next) =>
{
    if (!httpContext.Request.Path.Equals("/.well-known/security.txt", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    var securityFilePath = Path.Combine(app.Environment.WebRootPath, ".well-known", "security.txt");
    if (!File.Exists(securityFilePath))
    {
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    httpContext.Response.ContentType = "text/plain; charset=utf-8";
    httpContext.Response.ContentLength = new FileInfo(securityFilePath).Length;

    if (HttpMethods.IsHead(httpContext.Request.Method))
    {
        return;
    }

    await httpContext.Response.SendFileAsync(securityFilePath, httpContext.RequestAborted);
});

app.Use(async (httpContext, next) =>
{
    if (!TryResolveMobileAssociationFile(httpContext.Request.Path, out var fileName, out var contentType))
    {
        await next();
        return;
    }

    var filePath = Path.Combine(app.Environment.WebRootPath, ".well-known", fileName);
    if (!File.Exists(filePath))
    {
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    httpContext.Response.ContentType = contentType;
    httpContext.Response.Headers.CacheControl = "public, max-age=3600";
    httpContext.Response.ContentLength = new FileInfo(filePath).Length;

    if (HttpMethods.IsHead(httpContext.Request.Method))
    {
        return;
    }

    await httpContext.Response.SendFileAsync(filePath, httpContext.RequestAborted);
});

app.UseAntiforgery();
app.UseRateLimiter();

app.Use(async (httpContext, next) =>
{
    if (IsBlockedPublicAudioPath(httpContext.Request.Path))
    {
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await next();
});

// Serve runtime-uploaded files absent from the build manifest. Known static
// endpoints use MapStaticAssets; publish validation and quiesced deployment keep
// their precomputed lengths/hashes consistent with the files on disk.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = static context =>
    {
        if (IsStaticImageResponse(context.Context.Response.ContentType, context.File.Name))
        {
            ApplyImageCacheHeaders(context.Context.Response);
            return;
        }

        if (IsLongLivedStaticAsset(context.Context.Request.Path, context.Context.Response.ContentType, context.File.Name))
        {
            context.Context.Response.Headers.CacheControl = LongLivedStaticCacheControl;
        }
    }
});

app.Use(async (httpContext, next) =>
{
    if (await TryServeBundledBlazorRuntimeScriptAsync(httpContext))
    {
        return;
    }

    await next();
});

app.MapGet("/api/website-promotion/{page}", async (string page, IAdminManagementService management, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var promotion = await management.GetActivePromotionAsync(page, context.RequestAborted);
    if (promotion is null) return Results.NoContent();
    return Results.Ok(new
    {
        promotion.Id, promotion.Description, promotion.Link, promotion.DisplayLimit,
        remainingMs = (promotion.EndsAt - DateTimeOffset.UtcNow)?.TotalMilliseconds,
        image = StoryItem.RewriteImagePathForBrowser(promotion.ImagePath)
    });
});

app.MapGet("/healthz", (HttpContext httpContext) =>
{
    httpContext.Response.Headers.CacheControl = "no-store";
    httpContext.Response.Headers["X-Schink-Release"] = deploymentRelease;
    return Results.Text("ok", "text/plain; charset=utf-8");
});

app.MapGet("/media/image", async (
    string? src,
    IHttpClientFactory httpClientFactory,
    HttpContext httpContext) =>
{
    if (string.IsNullOrWhiteSpace(src) ||
        !Uri.TryCreate(src, UriKind.Absolute, out var sourceUri))
    {
        return Results.BadRequest();
    }

    if (!IsAllowedImageProxySource(sourceUri))
    {
        return Results.Forbid();
    }

    return await ProxyImageFromOriginAsync(httpContext, httpClientFactory, sourceUri);
});

app.MapGet("/media/audio/{slug}", async (
    string slug,
    string? token,
    IAudioAccessService audioAccessService,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    ICharacterCatalogService characterCatalogService,
    IWebHostEnvironment environment,
    IStoryMediaStorageService storyMediaStorageService,
    HttpContext httpContext) =>
{
    if (!IsLikelySameSiteMediaRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!audioAccessService.IsTokenValid(slug, token, out var allowsGuestPlayback))
    {
        return Results.Unauthorized();
    }

    var story = await storyCatalogService.FindAnyBySlugAsync(slug, httpContext.RequestAborted);
    if (story is not null)
    {
        var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                            ?? httpContext.User.Identity?.Name;
        var requirement = StoryAccessPolicy.ResolveRequirement("luister", story);
        var hasStoryAccess = (allowsGuestPlayback && requirement == StoryAccessRequirement.Free) || await HasRequiredStoryAccessAsync(
            subscriptionLedgerService,
            signedInEmail,
            requirement,
            httpContext.RequestAborted);
        if (!hasStoryAccess)
        {
            return httpContext.User.Identity?.IsAuthenticated == true
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        ApplyAudioResponseSecurityHeaders(httpContext);

        if (string.Equals(story.AudioProvider, "r2", StringComparison.OrdinalIgnoreCase))
        {
            var readUri = await storyMediaStorageService.CreateAudioReadUrlAsync(
                story.AudioBucket,
                story.AudioFileName,
                TimeSpan.FromMinutes(30),
                httpContext.RequestAborted);
            if (readUri is null)
            {
                return Results.NotFound();
            }

            return Results.Redirect(readUri.ToString(), permanent: false, preserveMethod: true);
        }

        if (!string.Equals(story.AudioProvider, "local", StringComparison.OrdinalIgnoreCase))
        {
            return Results.NotFound();
        }

        if (!TryResolveLocalAudioPath(environment.ContentRootPath, story.AudioFileName, out var audioFilePath))
        {
            return Results.Forbid();
        }

        if (!File.Exists(audioFilePath))
        {
            return Results.NotFound();
        }

        var audioMimeType = ResolveAudioMimeType(story.AudioContentType, story.AudioFileName);
        return Results.File(audioFilePath, audioMimeType, enableRangeProcessing: true);
    }

    var characterClip = await characterCatalogService.FindPublishedAudioClipByStreamSlugAsync(slug, httpContext.RequestAborted);
    if (characterClip is null)
    {
        return Results.NotFound();
    }

    ApplyAudioResponseSecurityHeaders(httpContext);

    if (string.Equals(characterClip.AudioProvider, "r2", StringComparison.OrdinalIgnoreCase))
    {
        var readUri = await storyMediaStorageService.CreateAudioReadUrlAsync(
            null,
            characterClip.AudioObjectKey,
            TimeSpan.FromMinutes(30),
            httpContext.RequestAborted);
        if (readUri is null)
        {
            return Results.NotFound();
        }

        return Results.Redirect(readUri.ToString(), permanent: false, preserveMethod: true);
    }

    if (!string.Equals(characterClip.AudioProvider, "local", StringComparison.OrdinalIgnoreCase))
    {
        return Results.NotFound();
    }

    if (!TryResolveLocalAudioPath(environment.ContentRootPath, characterClip.AudioObjectKey, out var characterAudioFilePath))
    {
        return Results.Forbid();
    }

    if (!File.Exists(characterAudioFilePath))
    {
        return Results.NotFound();
    }

    var characterAudioMimeType = ResolveAudioMimeType(characterClip.AudioContentType, characterClip.AudioObjectKey);
    return Results.File(characterAudioFilePath, characterAudioMimeType, enableRangeProcessing: true);
}).RequireRateLimiting("audio-stream");

app.MapGet("/media/video/{slug}", async (
    string slug,
    string? token,
    IVideoAccessService videoAccessService,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryMediaStorageService storyMediaStorageService,
    HttpContext httpContext) =>
{
    if (!IsLikelySameSiteMediaRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!videoAccessService.IsTokenValid(slug, token, out var allowsGuestPlayback))
    {
        return Results.Unauthorized();
    }

    var story = await storyCatalogService.FindAnyBySlugAsync(slug, httpContext.RequestAborted);
    if (story is null ||
        !string.Equals(story.StoryType, "video", StringComparison.OrdinalIgnoreCase) ||
        string.IsNullOrWhiteSpace(story.VideoObjectKey))
    {
        return Results.NotFound();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                        ?? httpContext.User.Identity?.Name;
    var requirement = StoryAccessPolicy.ResolveRequirement("luister", story);
    var hasStoryAccess = (allowsGuestPlayback && requirement == StoryAccessRequirement.Free) || await HasRequiredStoryAccessAsync(
        subscriptionLedgerService,
        signedInEmail,
        requirement,
        httpContext.RequestAborted);
    if (!hasStoryAccess)
    {
        return httpContext.User.Identity?.IsAuthenticated == true
            ? Results.Forbid()
            : Results.Unauthorized();
    }

    ApplyVideoResponseSecurityHeaders(httpContext);
    var readUri = await storyMediaStorageService.CreateVideoReadUrlAsync(
        story.VideoBucket,
        story.VideoObjectKey,
        TimeSpan.FromMinutes(30),
        httpContext.RequestAborted);
    if (readUri is null)
    {
        return Results.NotFound();
    }

    return Results.Redirect(readUri.ToString(), permanent: false, preserveMethod: true);
}).RequireRateLimiting("video-stream");

app.MapGet("/media/resources/{resourceDocumentId:guid}", async (
    Guid resourceDocumentId,
    IResourceCatalogService resourceCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IEngagementTrackingService engagementTrackingService,
    IResourceDocumentStorageService resourceDocumentStorageService,
    HttpContext httpContext) =>
{
    var download = httpContext.Request.Query["download"] == "1";
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        if (download)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.Redirect(QueryHelpers.AddQueryString(
                "/teken-in", "returnUrl", PromoGiftDownload.PathFor(resourceDocumentId)));
        }

        return Results.Unauthorized();
    }

    var document = await resourceCatalogService.GetDocumentDownloadAsync(resourceDocumentId, httpContext.RequestAborted);
    if (document is null)
    {
        return Results.NotFound();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Forbid();
    }

    if (!await HasAccessToResourceDocumentAsync(
            subscriptionLedgerService,
            signedInEmail,
            document.RequiredTierCode,
            httpContext.RequestAborted))
    {
        return Results.Forbid();
    }

    var resourceStream = await resourceDocumentStorageService.OpenReadAsync(
        document.StorageBucket,
        document.StorageObjectKey,
        httpContext.RequestAborted);
    if (resourceStream is null)
    {
        return Results.NotFound();
    }

    httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    httpContext.Response.Headers.Expires = "0";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    if (!download)
    {
        httpContext.Response.Headers.ContentDisposition = $"inline; filename*=UTF-8''{Uri.EscapeDataString(document.DownloadFileName)}";
    }

    await engagementTrackingService.RecordResourceDownloadAsync(
        signedInEmail,
        document.ResourceDocumentId,
        httpContext.Request.Path.Value,
        httpContext.RequestAborted);

    return Results.File(resourceStream.Content, resourceStream.ContentType,
        fileDownloadName: download ? document.DownloadFileName : null,
        lastModified: resourceStream.LastModified ?? document.LastModified);
});

app.MapGet("/media/resources/{resourceDocumentId:guid}/preview", async (
    Guid resourceDocumentId,
    IResourceCatalogService resourceCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IResourceDocumentStorageService resourceDocumentStorageService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    var preview = await resourceCatalogService.GetDocumentPreviewAsync(resourceDocumentId, httpContext.RequestAborted);
    if (preview is null)
    {
        return Results.NotFound();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInEmail) ||
        !await HasAccessToResourceDocumentAsync(
            subscriptionLedgerService,
            signedInEmail,
            preview.RequiredTierCode,
            httpContext.RequestAborted))
    {
        return Results.Forbid();
    }

    var previewStream = await resourceDocumentStorageService.OpenReadAsync(
        preview.StorageBucket,
        preview.StorageObjectKey,
        httpContext.RequestAborted);
    if (previewStream is null)
    {
        return Results.NotFound();
    }

    httpContext.Response.Headers.CacheControl = "public, max-age=86400";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";

    return Results.File(previewStream.Content, previewStream.ContentType, lastModified: previewStream.LastModified ?? preview.LastModified);
});

app.MapGet("/betaal/payfast/{planSlug}", (string planSlug) =>
    Results.Redirect($"/betaal/{Uri.EscapeDataString(planSlug)}?provider=payfast"));

app.MapGet("/betaal/paystack/{planSlug}", (string planSlug) =>
    Results.Redirect($"/betaal/{Uri.EscapeDataString(planSlug)}?provider=paystack"));

app.MapGet("/betaalherinneringe/stop", async (
    string? id,
    string? token,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    HttpContext httpContext) =>
{
    var stopped = !string.IsNullOrWhiteSpace(id) &&
                  !string.IsNullOrWhiteSpace(token) &&
                  await abandonedCartRecoveryService.OptOutAsync(id, token, httpContext.RequestAborted);
    var message = stopped
        ? "Hierdie betaalherinneringe is gestop."
        : "Ons kon nie hierdie betaalherinnering vind nie.";

    return Results.Content($$"""
        <!doctype html>
        <html lang="af">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>Schink Stories | Betaalherinneringe</title>
        </head>
        <body style="margin:0;background:#f6f3ee;font-family:Arial,Helvetica,sans-serif;color:#222;">
          <main style="max-width:560px;margin:56px auto;padding:28px;background:#fff;border-radius:8px;">
            <h1 style="font-size:28px;line-height:36px;margin:0 0 12px;">{{WebUtility.HtmlEncode(message)}}</h1>
            <p style="font-size:16px;line-height:24px;margin:0 0 22px;">Jy kan enige tyd weer by Schink Stories inteken of 'n winkelbestelling begin.</p>
            <a href="/" style="display:inline-block;background:#f3b23f;color:#222;text-decoration:none;font-weight:bold;border-radius:6px;padding:12px 18px;">Gaan terug Schink toe</a>
          </main>
        </body>
        </html>
        """, "text/html; charset=utf-8");
});

app.MapGet("/betaalherinneringe/gaan", async (
    string? id,
    string? token,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoreOrderService storeOrderService,
    StoreReceiptAccess receiptAccess,
    PaystackCheckoutService paystackCheckoutService,
    PayFastCheckoutService payFastCheckoutService,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    SetAbandonedCartRecoveryResponseHeaders(httpContext);

    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(token))
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/opsies", "betaling", "herinnering-verval"));
    }

    var recovery = await abandonedCartRecoveryService.GetActiveRecoveryAsync(id, token, httpContext.RequestAborted);
    if (recovery is null)
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/opsies", "betaling", "herinnering-verval"));
    }

    if (string.Equals(recovery.SourceType, "subscription", StringComparison.OrdinalIgnoreCase))
    {
        var plan = PaymentPlanCatalog.FindByTierCode(recovery.SourceKey);
        if (plan is null)
        {
            return Results.Redirect(QueryHelpers.AddQueryString("/opsies", "betaling", "herinnering-verval"));
        }

        var hasActiveTierSubscription = await subscriptionLedgerService.HasBillableSubscriptionForTierAsync(
            recovery.CustomerEmail,
            plan.TierCode,
            httpContext.RequestAborted);
        if (hasActiveTierSubscription)
        {
            await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
                recovery.CustomerEmail,
                plan.TierCode,
                "duplicate_suppressed",
                httpContext.RequestAborted);

            logger.LogInformation(
                "Blocked duplicate abandoned-cart checkout for active tier. recovery_id={RecoveryId} tier={TierCode} email={Email}",
                recovery.RecoveryId,
                plan.TierCode,
                recovery.CustomerEmail);

            var duplicateRedirectPath = QueryHelpers.AddQueryString(
                "/opsies",
                new Dictionary<string, string?>
                {
                    ["betaling"] = "reeds-ingeteken",
                    ["tier"] = plan.TierCode
            });
            return Results.Redirect(duplicateRedirectPath);
        }

        var checkoutAssessment = await subscriptionLedgerService.AssessSubscriptionCheckoutAsync(
            recovery.CustomerEmail,
            plan.TierCode,
            httpContext.RequestAborted);
        if (SubscriptionCheckoutTransitionKinds.BlocksCheckout(checkoutAssessment.TransitionKind))
        {
            return Results.Redirect(BuildUpgradeWarningRedirectPath(
                checkoutAssessment, plan, recovery.Provider, discountCode: null, returnUrl: null));
        }

        var hasActivePaidSubscription = await subscriptionLedgerService.HasBillablePaidSubscriptionAsync(
            recovery.CustomerEmail,
            httpContext.RequestAborted);
        if (hasActivePaidSubscription || checkoutAssessment.TransitionKind == SubscriptionCheckoutTransitionKinds.PlanChange)
        {
            var planChangeResult = await subscriptionLedgerService.ChangePaidSubscriptionPlanAsync(
                recovery.CustomerEmail,
                plan.Slug,
                httpContext.RequestAborted);
            if (planChangeResult.IsSuccess)
            {
                await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
                    recovery.CustomerEmail,
                    plan.TierCode,
                    "paid",
                    httpContext.RequestAborted);
            }

            logger.LogInformation(
                "Handled abandoned-cart paid plan change. recovery_id={RecoveryId} tier={TierCode} email={Email} success={Success} change_type={ChangeType}",
                recovery.RecoveryId,
                plan.TierCode,
                recovery.CustomerEmail,
                planChangeResult.IsSuccess,
                planChangeResult.ChangeType);

            return Results.Redirect(BuildPlanChangeRedirectPath(planChangeResult, plan));
        }

        var hasPendingPaystackRepair = await subscriptionLedgerService.HasPendingPaystackRepairForTierAsync(
            recovery.CustomerEmail,
            plan.TierCode,
            httpContext.RequestAborted);
        if (hasPendingPaystackRepair)
        {
            logger.LogInformation(
                "Blocked duplicate abandoned-cart checkout for pending Paystack repair. recovery_id={RecoveryId} tier={TierCode} email={Email}",
                recovery.RecoveryId,
                plan.TierCode,
                recovery.CustomerEmail);

            return Results.Redirect(QueryHelpers.AddQueryString(
                "/intekening-en-betaling",
                "rekening",
                "herstel-besig"));
        }

        if (string.Equals(recovery.Provider, "paystack", StringComparison.OrdinalIgnoreCase))
        {
            var recoveredRedirect = await TryRedirectRecoveredPaystackSubscriptionAsync(
                plan,
                recovery.CustomerEmail,
                returnUrl: null,
                paystackCheckoutService,
                subscriptionLedgerService,
                abandonedCartRecoveryService,
                logger,
                httpContext);
            if (recoveredRedirect is not null)
            {
                return recoveredRedirect;
            }

            var checkoutResult = await paystackCheckoutService.InitializeCheckoutForEmailAsync(
                plan,
                recovery.CustomerEmail,
                httpContext,
                returnUrl: null,
                httpContext.RequestAborted);
            if (checkoutResult.IsSuccess && !string.IsNullOrWhiteSpace(checkoutResult.AuthorizationUrl))
            {
                var html = BuildAbandonedCartRecoveryCheckoutPageHtml(
                    plan,
                    "Paystack",
                    checkoutResult.AuthorizationUrl,
                    payFastCheckoutForm: null,
                    CspConstants.GetNonce(httpContext));
                return Results.Content(html, "text/html; charset=utf-8");
            }

            logger.LogWarning(
                "Abandoned subscription Paystack continue failed. recovery_id={RecoveryId} error={Error}",
                recovery.RecoveryId,
                checkoutResult.ErrorMessage);
            return Results.Redirect(BuildAbandonedCartRecoveryFailureRedirectPath(plan));
        }

        var (firstName, lastName) = SplitRecoveryName(recovery.CustomerName);
        if (payFastCheckoutService.TryBuildCheckoutForBuyer(
            plan,
            httpContext,
            returnUrl: null,
            firstName,
            lastName,
            recovery.CustomerEmail,
            out var checkoutForm,
            out var errorMessage))
        {
            var html = BuildAbandonedCartRecoveryCheckoutPageHtml(
                plan,
                "PayFast",
                checkoutUrl: null,
                checkoutForm,
                CspConstants.GetNonce(httpContext));
            return Results.Content(html, "text/html; charset=utf-8");
        }

        logger.LogWarning(
            "Abandoned subscription PayFast continue failed. recovery_id={RecoveryId} error={Error}",
            recovery.RecoveryId,
            errorMessage);
        return Results.Redirect(BuildAbandonedCartRecoveryFailureRedirectPath(plan));
    }

    if (string.Equals(recovery.SourceType, "store_order", StringComparison.OrdinalIgnoreCase))
    {
        var order = await storeOrderService.GetOrderByReferenceAsync(recovery.CheckoutReference, httpContext.RequestAborted);
        if (order is null)
        {
            return Results.Redirect("/winkel");
        }

        receiptAccess.Grant(httpContext, order.OrderReference);

        if (string.Equals(order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
                "store_order",
                order.OrderReference,
                "paid",
                httpContext.RequestAborted);
            return Results.Redirect(BuildStorePageRedirectPath("sukses", order.ProductSlug, order.OrderReference));
        }

        var freshOrderItems = AddStoreDeliveryLineItem(order.Items.Select(item => new StoreOrderItemDraft(
            item.ProductSlug,
            item.ProductName,
            item.Quantity,
            item.UnitPriceZar)).ToArray(), order.DeliveryFeeWaived);

        var freshDraft = new StoreOrderDraft(
            OrderReference: BuildStoreOrderReference(order.ProductSlug),
            ProductSlug: order.ProductSlug,
            ProductName: order.ProductName,
            Quantity: order.Quantity,
            UnitPriceZar: order.UnitPriceZar,
            Items: freshOrderItems,
            DeliveryFeeWaived: order.DeliveryFeeWaived,
            CustomerName: order.CustomerName,
            CustomerEmail: order.CustomerEmail,
            CustomerPhone: order.CustomerPhone,
            DeliveryAddressLine1: order.DeliveryAddressLine1,
            DeliveryAddressLine2: order.DeliveryAddressLine2,
            DeliverySuburb: order.DeliverySuburb,
            DeliveryCity: order.DeliveryCity,
            DeliveryPostalCode: order.DeliveryPostalCode,
            Notes: order.Notes,
            AnalyticsVisitorId: order.AnalyticsVisitorId);
        var createResult = await storeOrderService.CreatePendingOrderAsync(freshDraft, httpContext.RequestAborted);
        if (!createResult.IsSuccess || createResult.Order is null)
        {
            return Results.Redirect(BuildStorePageRedirectPath("misluk", order.ProductSlug, order.OrderReference, createResult.ErrorMessage));
        }

        receiptAccess.Grant(httpContext, createResult.Order.OrderReference);

        var callbackPath = QueryHelpers.AddQueryString("/winkel/paystack/callback", new Dictionary<string, string?>
        {
            ["verwysing"] = createResult.Order.OrderReference
        });
        var checkoutResult = await paystackCheckoutService.InitializeStoreCheckoutAsync(
            new StorePaystackCheckoutRequest(
                OrderReference: createResult.Order.OrderReference,
                ProductSlug: createResult.Order.ProductSlug,
                ProductName: createResult.Order.ProductName,
                Quantity: createResult.Order.Quantity,
                ItemSummary: BuildStoreItemSummary(freshDraft.Items),
                CustomerName: createResult.Order.CustomerName,
                CustomerEmail: createResult.Order.CustomerEmail,
                CustomerPhone: createResult.Order.CustomerPhone,
                AmountInCents: decimal.ToInt32(decimal.Round(createResult.Order.TotalPriceZar * 100m, 0, MidpointRounding.AwayFromZero)),
                CallbackPath: callbackPath,
                CancelPath: BuildStorePageRedirectPath(
                    paymentStatus: "gekanselleer",
                    productSlug: createResult.Order.ProductSlug,
                    orderReference: createResult.Order.OrderReference)),
            httpContext,
            httpContext.RequestAborted);

        return checkoutResult.IsSuccess && !string.IsNullOrWhiteSpace(checkoutResult.AuthorizationUrl)
            ? Results.Redirect(checkoutResult.AuthorizationUrl)
            : Results.Redirect(BuildStorePageRedirectPath("misluk", order.ProductSlug, order.OrderReference, checkoutResult.ErrorMessage));
    }

    return Results.Redirect("/");
});

app.MapPost("/rekening/skuif-na-gratis", async (
    ISubscriptionLedgerService subscriptionLedgerService,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Redirect($"/teken-in?returnUrl={Uri.EscapeDataString("/luister")}");
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var result = await subscriptionLedgerService.TransferPaidSubscriptionToGratisAsync(
        signedInEmail,
        httpContext.RequestAborted);
    if (!result.IsSuccess)
    {
        logger.LogWarning(
            "Paid-to-free transfer failed. email={Email} error={Error}",
            signedInEmail,
            result.ErrorMessage);
        return Results.Redirect(QueryHelpers.AddQueryString("/intekening-en-betaling", "rekening", "gratis-misluk"));
    }

    return Results.Redirect(QueryHelpers.AddQueryString("/luister", "rekening", "gratis"));
})
.RequireRateLimiting("auth-submit")
.DisableAntiforgery();

app.MapPost("/rekening/herstel-intekening", async (
    ISubscriptionLedgerService subscriptionLedgerService,
    PaystackCheckoutService paystackCheckoutService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    IMemoryCache memoryCache,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Redirect($"/teken-in?returnUrl={Uri.EscapeDataString("/luister")}");
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Redirect($"/teken-in?returnUrl={Uri.EscapeDataString("/luister")}");
    }

    var assessment = await subscriptionLedgerService.AssessSubscriptionCheckoutAsync(signedInEmail, null, httpContext.RequestAborted);
    if (assessment.CustomerRecovery is not null)
    {
        return Results.Redirect("/intekening-en-betaling#herstel-betaling");
    }
    if (assessment.TransitionKind == SubscriptionCheckoutTransitionKinds.BillingVerificationRequired)
    {
        return Results.Redirect("/intekening-en-betaling");
    }

    var repairCacheKey = $"subscription-repair:{signedInEmail.Trim().ToLowerInvariant()}";
    if (memoryCache.TryGetValue(repairCacheKey, out _))
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/intekening-en-betaling", "rekening", "herstel-besig"));
    }

    memoryCache.Set(repairCacheKey, true, TimeSpan.FromMinutes(10));
    SubscriptionRepairResult repairResult;
    try
    {
        repairResult = await subscriptionLedgerService.TryRepairPaidSubscriptionAsync(
            signedInEmail,
            httpContext.RequestAborted);
    }
    catch
    {
        memoryCache.Remove(repairCacheKey);
        throw;
    }

    if (!repairResult.IsPending)
    {
        memoryCache.Remove(repairCacheKey);
    }

    if (repairResult.IsRecovered)
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/luister", "rekening", "hersteld"));
    }
    if (repairResult.IsPending)
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/intekening-en-betaling", "rekening", "herstel-besig"));
    }

    var plan = PaymentPlanCatalog.FindBySlug(repairResult.PlanSlug);
    if (plan is null)
    {
        logger.LogWarning(
            "Subscription repair could not resolve a fallback plan. email={Email} plan_slug={PlanSlug} error={Error}",
            signedInEmail,
            repairResult.PlanSlug,
            repairResult.ErrorMessage);
        return Results.Redirect(QueryHelpers.AddQueryString("/opsies", "rekening", "herstel-misluk"));
    }

    var recoveredRedirect = await TryRedirectRecoveredPaystackSubscriptionAsync(
        plan,
        signedInEmail,
        returnUrl: "/luister",
        paystackCheckoutService,
        subscriptionLedgerService,
        abandonedCartRecoveryService,
        logger,
        httpContext);
    if (recoveredRedirect is not null)
    {
        memoryCache.Remove(repairCacheKey);
        return recoveredRedirect;
    }

    return Results.Redirect($"/betaal/{Uri.EscapeDataString(plan.Slug)}?provider=paystack&returnUrl={Uri.EscapeDataString("/luister")}");
})
.RequireRateLimiting("auth-submit")
.DisableAntiforgery();

app.MapGet("/betaal/{planSlug}", async (
    string planSlug,
    string? provider,
    string? discountCode,
    string? returnUrl,
    string? bevestigOorgang,
    PayFastCheckoutService payFastCheckoutService,
    PaystackCheckoutService paystackCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    IAntiforgery antiforgery,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        var checkoutPath = $"{httpContext.Request.Path}{httpContext.Request.QueryString}";
        var encodedReturnUrl = Uri.EscapeDataString(checkoutPath);
        return Results.Redirect($"/teken-in?returnUrl={encodedReturnUrl}");
    }

    var plan = PaymentPlanCatalog.FindBySlug(planSlug);
    if (plan is null || plan.IsAdminOnly)
    {
        return Results.NotFound();
    }

    var safeReturnUrl = GetSafeCheckoutReturnUrl(returnUrl, plan);

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var signedInDisplayName = httpContext.User.FindFirstValue(ClaimTypes.GivenName)
        ?? httpContext.User.FindFirstValue(ClaimTypes.Name)
        ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInDisplayName) ||
        signedInDisplayName.Contains('@', StringComparison.Ordinal))
    {
        signedInDisplayName = null;
    }
    else
    {
        signedInDisplayName = signedInDisplayName.Trim();
    }

    var requestBaseUrl = BuildPublicAbsoluteUrl(siteOptions.Value, "/");
    SubscriptionCodeSignupPreviewResult? discountPreview = null;
    if (!string.IsNullOrWhiteSpace(discountCode))
    {
        discountPreview = await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
            discountCode,
            plan.TierCode,
            httpContext.RequestAborted);
        if (!discountPreview.IsValid)
        {
            return Results.Redirect(BuildSubscriptionPaymentRedirectPath("kode-ongeldig", plan.Slug, safeReturnUrl));
        }

        if (string.Equals(discountPreview.DiscountKind, SubscriptionDiscountKinds.FreeAccess, StringComparison.Ordinal) &&
            discountPreview.BypassesPayment)
        {
            var currentAccess = await subscriptionLedgerService.AssessSubscriptionCheckoutAsync(
                signedInEmail,
                plan.TierCode,
                httpContext.RequestAborted);
            SetPlanChangeConfirmationResponseHeaders(httpContext);
            var antiforgeryTokens = antiforgery.GetAndStoreTokens(httpContext);
            return Results.Content(
                BuildPlanChangeConfirmationPage(
                    plan,
                    currentAccess with { TransitionKind = SubscriptionCheckoutTransitionKinds.FreeAccess },
                    selectedProvider: "paystack",
                    discountCode,
                    safeReturnUrl,
                    antiforgeryTokens,
                    isFreeAccessCode: true),
                "text/html; charset=utf-8");
        }
    }

    if (!TryResolvePaymentProvider(provider, out var selectedProvider))
    {
        return Results.BadRequest(new { message = "Ongeldige betaalverskaffer. Gebruik 'paystack' of 'payfast'." });
    }

    if (!string.IsNullOrWhiteSpace(discountCode) &&
        !string.Equals(selectedProvider, "paystack", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new { message = "Afslagkodes werk net met Paystack-betalings." });
    }

    var checkoutAssessment = await subscriptionLedgerService.AssessSubscriptionCheckoutAsync(
        signedInEmail,
        plan.TierCode,
        httpContext.RequestAborted);
    if (SubscriptionCheckoutTransitionKinds.BlocksCheckout(checkoutAssessment.TransitionKind))
    {
        return Results.Redirect(BuildUpgradeWarningRedirectPath(
            checkoutAssessment, plan, selectedProvider, discountCode, safeReturnUrl));
    }

    var hasActiveTierSubscription = await subscriptionLedgerService.HasBillableSubscriptionForTierAsync(
        signedInEmail,
        plan.TierCode,
        httpContext.RequestAborted);
    var isSameBillingProvider = string.Equals(
        checkoutAssessment.CurrentProvider,
        selectedProvider,
        StringComparison.OrdinalIgnoreCase);
    var shouldBlockDuplicateTier = hasActiveTierSubscription &&
        (isSameBillingProvider ||
         string.Equals(
             checkoutAssessment.TransitionKind,
             SubscriptionCheckoutTransitionKinds.PlanChange,
             StringComparison.OrdinalIgnoreCase) ||
         string.Equals(
             checkoutAssessment.TransitionKind,
             SubscriptionCheckoutTransitionKinds.NewCheckout,
             StringComparison.OrdinalIgnoreCase));
    if (shouldBlockDuplicateTier)
    {
        logger.LogInformation(
            "Blocked duplicate checkout for active tier. plan={PlanSlug} tier={TierCode} email={Email}",
            plan.Slug,
            plan.TierCode,
            signedInEmail);

        var duplicateRedirectQuery = new Dictionary<string, string?>
        {
            ["betaling"] = "reeds-ingeteken",
            ["tier"] = plan.TierCode
        };
        if (!string.IsNullOrWhiteSpace(safeReturnUrl))
        {
            duplicateRedirectQuery["returnUrl"] = safeReturnUrl;
        }
        var duplicateRedirectPath = QueryHelpers.AddQueryString("/opsies", duplicateRedirectQuery);
        return Results.Redirect(duplicateRedirectPath);
    }

    if (string.Equals(
            checkoutAssessment.TransitionKind,
            SubscriptionCheckoutTransitionKinds.PlanChange,
            StringComparison.OrdinalIgnoreCase))
    {
        SetPlanChangeConfirmationResponseHeaders(httpContext);
        var antiforgeryTokens = antiforgery.GetAndStoreTokens(httpContext);
        return Results.Content(
            BuildPlanChangeConfirmationPage(
                plan,
                checkoutAssessment,
                selectedProvider,
                discountCode,
                safeReturnUrl,
                antiforgeryTokens,
                isFreeAccessCode: false),
            "text/html; charset=utf-8");
    }

    if (!string.Equals(
            checkoutAssessment.TransitionKind,
            SubscriptionCheckoutTransitionKinds.NewCheckout,
            StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(
            bevestigOorgang,
            checkoutAssessment.TransitionKind,
            StringComparison.OrdinalIgnoreCase))
    {
        return Results.Redirect(BuildUpgradeWarningRedirectPath(
            checkoutAssessment,
            plan,
            selectedProvider,
            discountCode,
            safeReturnUrl));
    }

    var hasPendingPaystackRepair = await subscriptionLedgerService.HasPendingPaystackRepairForTierAsync(
        signedInEmail,
        plan.TierCode,
        httpContext.RequestAborted);
    if (hasPendingPaystackRepair)
    {
        logger.LogInformation(
            "Blocked duplicate checkout for pending Paystack repair. plan={PlanSlug} tier={TierCode} email={Email}",
            plan.Slug,
            plan.TierCode,
            signedInEmail);

        return Results.Redirect(QueryHelpers.AddQueryString(
            "/intekening-en-betaling",
            "rekening",
            "herstel-besig"));
    }

    if (string.Equals(selectedProvider, "paystack", StringComparison.OrdinalIgnoreCase))
    {
        if (!string.IsNullOrWhiteSpace(discountCode))
        {
            discountPreview ??= await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
                    discountCode,
                    plan.TierCode,
                    httpContext.RequestAborted);
            if (!discountPreview.IsValid ||
                !string.Equals(discountPreview.DiscountKind, SubscriptionDiscountKinds.Percentage, StringComparison.Ordinal))
            {
                return Results.BadRequest(new { message = discountPreview.ErrorMessage ?? "Hierdie afslagkode is nie geldig vir die gekose plan nie." });
            }

            var discountedCheckoutResult = await paystackCheckoutService.InitializeDiscountedAuthorizationCheckoutAsync(
                plan,
                discountCode,
                discountPreview,
                httpContext,
                safeReturnUrl,
                httpContext.RequestAborted);
            if (!discountedCheckoutResult.IsSuccess || string.IsNullOrWhiteSpace(discountedCheckoutResult.AuthorizationUrl))
            {
                return Results.Problem(
                    title: "Kon nie afslagbetaling begin nie",
                    detail: discountedCheckoutResult.ErrorMessage ?? "Paystack afslagcheckout kon nie begin nie.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            if (!string.IsNullOrWhiteSpace(discountedCheckoutResult.Reference))
            {
                await abandonedCartRecoveryService.StartSequenceAsync(
                    new AbandonedCartRecoveryStartRequest(
                        SourceType: "subscription",
                        SourceKey: plan.TierCode,
                        CheckoutReference: discountedCheckoutResult.Reference,
                        Provider: "paystack",
                        CustomerEmail: signedInEmail ?? string.Empty,
                        CustomerName: signedInDisplayName,
                        ItemName: plan.Name,
                        ItemSummary: $"{plan.ItemDescription} Afslagkode: {discountCode.Trim()}",
                        CartTotalZar: discountPreview.DiscountedAmountZar ?? plan.Amount,
                        CheckoutUrl: discountedCheckoutResult.AuthorizationUrl,
                        OptOutBaseUrl: requestBaseUrl),
                    httpContext.RequestAborted);
            }

            return Results.Redirect(discountedCheckoutResult.AuthorizationUrl);
        }

        var recoveredRedirect = await TryRedirectRecoveredPaystackSubscriptionAsync(
            plan,
            signedInEmail ?? string.Empty,
            safeReturnUrl,
            paystackCheckoutService,
            subscriptionLedgerService,
            abandonedCartRecoveryService,
            logger,
            httpContext);
        if (recoveredRedirect is not null)
        {
            return recoveredRedirect;
        }

        var checkoutResult = await paystackCheckoutService.InitializeCheckoutAsync(plan, httpContext, safeReturnUrl, httpContext.RequestAborted);
        if (!checkoutResult.IsSuccess || string.IsNullOrWhiteSpace(checkoutResult.AuthorizationUrl))
        {
            return Results.Problem(
                title: "Kon nie betaling begin nie",
                detail: checkoutResult.ErrorMessage ?? "Paystack checkout kon nie begin nie.",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        logger.LogInformation(
            "Paystack checkout initialized. plan={PlanSlug} reference={Reference}",
            plan.Slug,
            checkoutResult.Reference);

        if (!string.IsNullOrWhiteSpace(checkoutResult.Reference))
        {
            await abandonedCartRecoveryService.StartSequenceAsync(
                new AbandonedCartRecoveryStartRequest(
                    SourceType: "subscription",
                    SourceKey: plan.TierCode,
                    CheckoutReference: checkoutResult.Reference,
                    Provider: "paystack",
                    CustomerEmail: signedInEmail ?? string.Empty,
                    CustomerName: signedInDisplayName,
                    ItemName: plan.Name,
                    ItemSummary: plan.ItemDescription,
                    CartTotalZar: plan.Amount,
                    CheckoutUrl: checkoutResult.AuthorizationUrl,
                    OptOutBaseUrl: requestBaseUrl),
                httpContext.RequestAborted);
        }

        return Results.Redirect(checkoutResult.AuthorizationUrl);
    }

    if (!payFastCheckoutService.TryBuildCheckout(plan, httpContext, safeReturnUrl, out var checkoutForm, out var errorMessage))
    {
        return Results.Problem(
            title: "Kon nie betaling begin nie",
            detail: errorMessage,
            statusCode: StatusCodes.Status500InternalServerError);
    }

    var html = payFastCheckoutService.BuildAutoSubmitFormHtml(
        checkoutForm,
        $"Jy betaal nou vir {plan.Name}.",
        CspConstants.GetNonce(httpContext));
    await abandonedCartRecoveryService.StartSequenceAsync(
        new AbandonedCartRecoveryStartRequest(
            SourceType: "subscription",
            SourceKey: plan.TierCode,
            CheckoutReference: checkoutForm.PaymentId,
            Provider: "payfast",
            CustomerEmail: signedInEmail ?? string.Empty,
            CustomerName: signedInDisplayName,
            ItemName: plan.Name,
            ItemSummary: plan.ItemDescription,
            CartTotalZar: plan.Amount,
            CheckoutUrl: BuildPublicAbsoluteUrl(siteOptions.Value, $"/betaal/{Uri.EscapeDataString(plan.Slug)}?provider=payfast"),
            OptOutBaseUrl: requestBaseUrl),
        httpContext.RequestAborted);
    httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    httpContext.Response.Headers.Expires = "0";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    return Results.Content(html, "text/html; charset=utf-8");
});

app.MapPost("/betaal/{planSlug}/verander", async (
    string planSlug,
    IAntiforgery antiforgery,
    ISubscriptionLedgerService subscriptionLedgerService,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Redirect($"/teken-in?returnUrl={Uri.EscapeDataString($"/betaal/{planSlug}")}");
    }

    try
    {
        await antiforgery.ValidateRequestAsync(httpContext);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest(new { message = "Hierdie bevestiging het verval. Gaan terug na die planblad en probeer weer." });
    }

    if (!httpContext.Request.HasFormContentType)
    {
        return Results.BadRequest(new { message = "Ongeldige planbevestiging." });
    }

    var plan = PaymentPlanCatalog.FindBySlug(planSlug);
    if (plan is null || plan.IsAdminOnly)
    {
        return Results.NotFound();
    }

    var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
    var provider = form["provider"].ToString();
    var discountCode = form["discountCode"].ToString();
    var safeReturnUrl = GetSafeCheckoutReturnUrl(form["returnUrl"].ToString(), plan);
    if (!TryResolvePaymentProvider(provider, out var selectedProvider) ||
        !string.Equals(selectedProvider, "paystack", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new { message = "Hierdie planverandering moet veilig deur Paystack verwerk word." });
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Redirect("/teken-in");
    }

    if (!string.IsNullOrWhiteSpace(discountCode))
    {
        var discountPreview = await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
            discountCode,
            plan.TierCode,
            httpContext.RequestAborted);
        if (!discountPreview.IsValid)
        {
            return Results.Redirect(BuildSubscriptionPaymentRedirectPath("kode-ongeldig", plan.Slug, safeReturnUrl));
        }

        if (string.Equals(discountPreview.DiscountKind, SubscriptionDiscountKinds.FreeAccess, StringComparison.Ordinal) &&
            discountPreview.BypassesPayment)
        {
            var applyResult = await subscriptionLedgerService.ApplySignupDiscountCodeAsync(
                signedInEmail,
                discountCode,
                plan.TierCode,
                httpContext.RequestAborted);
            if (applyResult.IsSuccess)
            {
                await httpContext.RequestServices
                    .GetRequiredService<IGratisSubscriberEmailSequenceService>()
                    .MarkPaidAsync(signedInEmail, httpContext.RequestAborted);
                if (ProfileAvatarCatalog.OnboardingReturnPath(safeReturnUrl) is not null)
                {
                    return Results.LocalRedirect(safeReturnUrl!);
                }

                return Results.Redirect(BuildSubscriptionPaymentRedirectPath("kode-toegepas", plan.Slug, safeReturnUrl));
            }

            return Results.Redirect(BuildSubscriptionPaymentRedirectPath("kode-misluk", plan.Slug, safeReturnUrl));
        }
    }

    var hasActiveTierSubscription = await subscriptionLedgerService.HasBillableSubscriptionForTierAsync(
        signedInEmail,
        plan.TierCode,
        httpContext.RequestAborted);
    if (hasActiveTierSubscription)
    {
        return Results.Redirect(QueryHelpers.AddQueryString(
            "/opsies",
            new Dictionary<string, string?>
            {
                ["betaling"] = "reeds-ingeteken",
                ["tier"] = plan.TierCode,
                ["returnUrl"] = safeReturnUrl
            }));
    }

    var checkoutAssessment = await subscriptionLedgerService.AssessSubscriptionCheckoutAsync(
        signedInEmail,
        plan.TierCode,
        httpContext.RequestAborted);
    if (SubscriptionCheckoutTransitionKinds.BlocksCheckout(checkoutAssessment.TransitionKind))
    {
        return Results.Redirect(BuildUpgradeWarningRedirectPath(
            checkoutAssessment, plan, selectedProvider, discountCode, safeReturnUrl));
    }

    if (!string.Equals(
            checkoutAssessment.TransitionKind,
            SubscriptionCheckoutTransitionKinds.PlanChange,
            StringComparison.OrdinalIgnoreCase))
    {
        var restartQuery = new Dictionary<string, string?>
        {
            ["provider"] = selectedProvider,
            ["returnUrl"] = safeReturnUrl
        };
        if (!string.IsNullOrWhiteSpace(discountCode))
        {
            restartQuery["discountCode"] = discountCode.Trim();
        }

        return Results.Redirect(QueryHelpers.AddQueryString(
            $"/betaal/{Uri.EscapeDataString(plan.Slug)}",
            restartQuery));
    }

    var planChangeResult = await subscriptionLedgerService.ChangePaidSubscriptionPlanAsync(
        signedInEmail,
        plan.Slug,
        httpContext.RequestAborted);

    logger.LogInformation(
        "Handled confirmed paid plan change. plan={PlanSlug} tier={TierCode} email={Email} success={Success} pending={Pending} change_type={ChangeType}",
        plan.Slug,
        plan.TierCode,
        signedInEmail,
        planChangeResult.IsSuccess,
        planChangeResult.IsPending,
        planChangeResult.ChangeType);

    return Results.Redirect(BuildPlanChangeRedirectPath(planChangeResult, plan, safeReturnUrl));
})
.RequireRateLimiting("auth-submit");

app.MapPost("/winkel/koop/paystack", async (
    HttpContext httpContext,
    IAntiforgery antiforgery,
    StoreReceiptAccess receiptAccess,
    PaystackCheckoutService paystackCheckoutService,
    IStoreOrderService storeOrderService,
    StoreCheckoutAnalytics checkoutAnalytics,
    IStoreCustomerDetailsService storeCustomerDetailsService,
    IStoreProductCatalogService storeProductCatalogService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    IOptions<SiteOptions> siteOptions,
    ILogger<Program> logger) =>
{
    if (!httpContext.Request.HasFormContentType)
    {
        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "misluk",
            message: "Gebruik asseblief die bestelvorm op die winkelblad."));
    }

    try
    {
        await antiforgery.ValidateRequestAsync(httpContext);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.Redirect(QueryHelpers.AddQueryString("/winkel/afreken", new Dictionary<string, string?>
        {
            ["betaling"] = "misluk",
            ["boodskap"] = "Jou betaalvorm het verval. Gaan jou bestelling na en probeer weer."
        }));
    }

    var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
    var visitorId = form["winkelAnalyticsVisitorId"].ToString();
    Guid? analyticsVisitorId = postHogSettings.IsConfigured && Guid.TryParseExact(visitorId, "D", out var parsedVisitorId) && parsedVisitorId != Guid.Empty
        ? parsedVisitorId
        : null;
    var availableProducts = await storeProductCatalogService.GetEnabledProductsAsync(httpContext.RequestAborted);
    if (!TryBuildStoreCheckoutDraft(form, availableProducts, out var draft, out var amountInCents, out var errorMessage, out var validationIssue))
    {
        checkoutAnalytics.RecordValidationFailure(httpContext.Response, analyticsVisitorId, validationIssue);
        var requestedProductSlug = GetFirstSelectedStoreProductSlugFromForm(form, availableProducts);
        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "misluk",
            productSlug: requestedProductSlug,
            message: errorMessage));
    }

    var storeDraft = draft! with { AnalyticsVisitorId = analyticsVisitorId };

    var preferencesError = await StoreCheckoutPreferences.SaveIfRequestedAsync(
        httpContext.User, form, storeDraft, storeCustomerDetailsService, httpContext.RequestAborted);
    if (preferencesError is not null)
        return Results.Redirect(QueryHelpers.AddQueryString("/winkel/afreken", new Dictionary<string, string?>
        {
            ["betaling"] = "misluk", ["boodskap"] = preferencesError
        }));

    var createResult = await storeOrderService.CreatePendingOrderAsync(storeDraft, httpContext.RequestAborted);
    if (!createResult.IsSuccess || createResult.Order is null)
    {
        logger.LogWarning(
            "Store order create failed. product={ProductSlug} email={Email} error={Error}",
            storeDraft.ProductSlug,
            storeDraft.CustomerEmail,
            createResult.ErrorMessage);

        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "misluk",
            productSlug: storeDraft.ProductSlug,
            message: createResult.ErrorMessage ?? "Kon nie jou bestelling nou begin nie."));
    }

    var callbackPath = QueryHelpers.AddQueryString("/winkel/paystack/callback", new Dictionary<string, string?>
    {
        ["verwysing"] = createResult.Order.OrderReference
    });

    receiptAccess.Grant(httpContext, createResult.Order.OrderReference, form["checkoutCartId"]);

    var checkoutResult = await paystackCheckoutService.InitializeStoreCheckoutAsync(
        new StorePaystackCheckoutRequest(
            OrderReference: createResult.Order.OrderReference,
            ProductSlug: storeDraft.ProductSlug,
            ProductName: storeDraft.ProductName,
            Quantity: storeDraft.Quantity,
            ItemSummary: BuildStoreItemSummary(storeDraft.Items),
            CustomerName: storeDraft.CustomerName,
            CustomerEmail: storeDraft.CustomerEmail,
            CustomerPhone: storeDraft.CustomerPhone,
            AmountInCents: amountInCents,
            CallbackPath: callbackPath,
            CancelPath: BuildStorePageRedirectPath(
                paymentStatus: "gekanselleer",
                productSlug: storeDraft.ProductSlug,
                orderReference: createResult.Order.OrderReference)),
        httpContext,
        httpContext.RequestAborted);

    if (!checkoutResult.IsSuccess || string.IsNullOrWhiteSpace(checkoutResult.AuthorizationUrl))
    {
        logger.LogWarning(
            "Store Paystack initialize failed. reference={Reference} product={ProductSlug} error={Error}",
            createResult.Order.OrderReference,
            storeDraft.ProductSlug,
            checkoutResult.ErrorMessage);

        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "misluk",
            productSlug: storeDraft.ProductSlug,
            orderReference: createResult.Order.OrderReference,
            message: checkoutResult.ErrorMessage ?? "Kon nie Paystack nou begin nie."));
    }

    logger.LogInformation(
        "Store Paystack checkout initialized. reference={Reference} product={ProductSlug} quantity={Quantity}",
        createResult.Order.OrderReference,
        storeDraft.ProductSlug,
        storeDraft.Quantity);

    var requestBaseUrl = BuildPublicAbsoluteUrl(siteOptions.Value, "/");
    await abandonedCartRecoveryService.StartSequenceAsync(
        new AbandonedCartRecoveryStartRequest(
            SourceType: "store_order",
            SourceKey: storeDraft.ProductSlug,
            CheckoutReference: createResult.Order.OrderReference,
            Provider: "paystack",
            CustomerEmail: storeDraft.CustomerEmail,
            CustomerName: storeDraft.CustomerName,
            ItemName: storeDraft.ProductName,
            ItemSummary: BuildStoreItemSummary(storeDraft.Items),
            CartTotalZar: createResult.Order.TotalPriceZar,
            CheckoutUrl: checkoutResult.AuthorizationUrl,
            OptOutBaseUrl: requestBaseUrl),
        httpContext.RequestAborted);

    return Results.Redirect(checkoutResult.AuthorizationUrl);
})
.DisableAntiforgery()
.RequireRateLimiting("store-checkout");

app.MapGet("/api/winkel/address-autocomplete", async (
    string? q,
    int? limit,
    IConfiguration configuration,
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    var query = (q ?? string.Empty).Trim();
    if (query.Length < 3)
    {
        return Results.Ok(new WinkelAddressAutocompleteResponse(query, []));
    }

    var apiKey = configuration["GeoApify:ApiKey"];
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        logger.LogWarning("Geoapify address autocomplete skipped: GeoApify:ApiKey is not configured.");
        return Results.Ok(new WinkelAddressAutocompleteResponse(query, []));
    }

    var resultLimit = Math.Clamp(limit ?? 5, 1, 8);
    var cacheKey = $"winkel-address-autocomplete:{query.ToLowerInvariant()}:{resultLimit}";
    if (memoryCache.TryGetValue<WinkelAddressAutocompleteResponse>(cacheKey, out var cachedResponse) &&
        cachedResponse is not null)
    {
        return Results.Ok(cachedResponse);
    }

    var requestUri = QueryHelpers.AddQueryString(
        "https://api.geoapify.com/v1/geocode/autocomplete",
        new Dictionary<string, string?>
        {
            ["text"] = query,
            ["format"] = "json",
            ["filter"] = "countrycode:za",
            ["limit"] = resultLimit.ToString(CultureInfo.InvariantCulture),
            ["apiKey"] = apiKey
        });

    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var httpClient = httpClientFactory.CreateClient();
        using var response = await httpClient.SendAsync(request, httpContext.RequestAborted);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Geoapify address autocomplete failed. Status={StatusCode}", (int)response.StatusCode);
            return Results.Ok(new WinkelAddressAutocompleteResponse(query, []));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(httpContext.RequestAborted);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: httpContext.RequestAborted);
        var suggestions = MapGeoapifyAddressSuggestions(document.RootElement)
            .Take(resultLimit)
            .ToArray();
        var autocompleteResponse = new WinkelAddressAutocompleteResponse(query, suggestions);
        memoryCache.Set(cacheKey, autocompleteResponse, TimeSpan.FromMinutes(15));

        return Results.Ok(autocompleteResponse);
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
    {
        logger.LogWarning(exception, "Geoapify address autocomplete request failed unexpectedly.");
        return Results.Ok(new WinkelAddressAutocompleteResponse(query, []));
    }
})
.RequireRateLimiting("store-address-autocomplete")
.DisableAntiforgery();

app.MapGet("/winkel/paystack/callback", async (
    string? reference,
    string? trxref,
    string? verwysing,
    HttpContext httpContext,
    PaystackCheckoutService paystackCheckoutService,
    IStoreOrderService storeOrderService,
    IStoreOrderNotificationService storeOrderNotificationService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger<Program> logger) =>
{
    var resolvedReference = ResolveStorePaymentReference(reference, trxref, verwysing);
    if (string.IsNullOrWhiteSpace(resolvedReference))
    {
        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "misluk",
            message: "Ons kon nie jou betaling verwysing vind nie."));
    }

    var verifyResult = await paystackCheckoutService.VerifyTransactionAsync(resolvedReference, httpContext.RequestAborted);
    if (!verifyResult.IsSuccess)
    {
        var existingOrder = await storeOrderService.GetOrderByReferenceAsync(resolvedReference, httpContext.RequestAborted);
        if (existingOrder is not null &&
            string.Equals(existingOrder.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            // Only an already authorized browser may read a receipt when verification is unavailable.
            return Results.Redirect(BuildStorePageRedirectPath(
                paymentStatus: "sukses",
                productSlug: existingOrder.ProductSlug,
                orderReference: existingOrder.OrderReference));
        }

        logger.LogWarning(
            "Store Paystack verify failed. reference={Reference} error={Error}",
            resolvedReference,
            verifyResult.ErrorMessage);

        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "verwerk",
            productSlug: existingOrder?.ProductSlug,
            orderReference: existingOrder?.OrderReference ?? resolvedReference,
            message: "Ons verwerk nog jou betaling. Kyk weer oor 'n oomblik."));
    }

    if (verifyResult.AmountInCents <= 0 || verifyResult.AmountInCents > int.MaxValue)
    {
        logger.LogWarning(
            "Store Paystack verify returned invalid amount. reference={Reference} amount={Amount}",
            resolvedReference,
            verifyResult.AmountInCents);

        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "verwerk",
            orderReference: resolvedReference,
            message: "Ons verwerk nog jou betaling."));
    }

    var paymentUpdate = new StoreOrderPaymentUpdate(
        OrderReference: verifyResult.Reference ?? resolvedReference,
        PaymentStatus: verifyResult.TransactionStatus ?? "pending",
        AmountInCents: (int)verifyResult.AmountInCents,
        Currency: verifyResult.Currency ?? "ZAR",
        CustomerEmail: verifyResult.CustomerEmail,
        ProviderTransactionId: verifyResult.ProviderTransactionId,
        PaidAt: verifyResult.PaidAt,
        StatusReason: verifyResult.GatewayResponse ?? verifyResult.ErrorMessage,
        RawPayload: verifyResult.RawPayload ?? string.Empty,
        Source: "verify");

    var updateResult = await storeOrderService.ApplyPaymentUpdateAsync(paymentUpdate, httpContext.RequestAborted);
    if (!updateResult.IsSuccess || updateResult.Order is null)
    {
        logger.LogWarning(
            "Store Paystack verify persistence failed. reference={Reference} error={Error}",
            resolvedReference,
            updateResult.ErrorMessage);

        return Results.Redirect(BuildStorePageRedirectPath(
            paymentStatus: "verwerk",
            orderReference: resolvedReference,
            message: updateResult.ErrorMessage ?? "Ons verwerk nog jou betaling."));
    }

    await TryNotifyPaidStoreOrderAsync(
        updateResult,
        storeOrderNotificationService,
        logger,
        httpContext.RequestAborted);

    if (string.Equals(updateResult.Order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
    {
        await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
            "store_order",
            updateResult.Order.OrderReference,
            "paid",
            CancellationToken.None);
    }

    return Results.Redirect(BuildStorePageRedirectPath(
        paymentStatus: ResolveStorePaymentStatusQueryValue(updateResult.Order.PaymentStatus),
        productSlug: updateResult.Order.ProductSlug,
        orderReference: updateResult.Order.OrderReference));
});

app.MapGet("/betaal/paystack/callback", async (
    string? reference,
    string? trxref,
    string? plan,
    string? returnUrl,
    PaystackCheckoutService paystackCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger<Program> logger,
    HttpContext httpContext) =>
{
    var resolvedReference = ResolveStorePaymentReference(reference, trxref, orderReference: null);
    if (string.IsNullOrWhiteSpace(resolvedReference))
    {
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("misluk", plan, returnUrl));
    }

    var verifyResult = await paystackCheckoutService.VerifyTransactionAsync(resolvedReference, httpContext.RequestAborted);
    if (!verifyResult.IsSuccess ||
        !IsSuccessfulPaystackTransactionStatus(verifyResult.TransactionStatus) ||
        string.IsNullOrWhiteSpace(verifyResult.RawPayload))
    {
        var sessionStatus = MapPaystackCheckoutSessionStatus(verifyResult.TransactionStatus);
        await paystackCheckoutService.MarkCheckoutSessionStatusAsync(
            resolvedReference,
            sessionStatus,
            httpContext.RequestAborted);

        logger.LogWarning(
            "Subscription Paystack callback verification did not confirm payment. reference={Reference} status={Status} error={Error}",
            resolvedReference,
            verifyResult.TransactionStatus,
            verifyResult.ErrorMessage);

        var paymentStatus = sessionStatus switch
        {
            "failed" => "misluk",
            "cancelled" => "gekanselleer",
            _ => "verwerk"
        };
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath(paymentStatus, plan, returnUrl));
    }

    var payload = TryBuildPaystackChargeSuccessPayload(verifyResult.RawPayload);
    if (payload is null)
    {
        logger.LogWarning("Subscription Paystack callback verify payload could not be converted. reference={Reference}", resolvedReference);
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan, returnUrl));
    }

    var persistResult = await subscriptionLedgerService.RecordPaystackEventAsync(payload, httpContext.RequestAborted);
    if (!persistResult.IsSuccess)
    {
        logger.LogWarning(
            "Subscription Paystack callback persistence failed. reference={Reference} error={Error}",
            resolvedReference,
            persistResult.ErrorMessage);

        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan, returnUrl));
    }

    var paidReference = verifyResult.Reference ?? resolvedReference;
    if (persistResult.IsCardVerification)
    {
        return Results.Redirect("/intekening-en-betaling");
    }
    if (persistResult.IsDeferred)
    {
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan, returnUrl));
    }

    await paystackCheckoutService.MarkCheckoutSessionStatusAsync(
        paidReference,
        "paid",
        httpContext.RequestAborted);
    await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
        "subscription",
        paidReference,
        "paid",
        CancellationToken.None);

    var selectedPlan = PaymentPlanCatalog.FindBySlug(plan);
    await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
        verifyResult.CustomerEmail,
        selectedPlan?.TierCode,
        "paid",
        CancellationToken.None);
    await httpContext.RequestServices
        .GetRequiredService<IGratisSubscriberEmailSequenceService>()
        .MarkPaidAsync(verifyResult.CustomerEmail, CancellationToken.None);

    return Results.Redirect(ResolveSuccessfulSubscriptionPaymentReturnPath(plan, returnUrl));
});

app.MapPost("/api/payfast/notify", async (
    HttpContext httpContext,
    PayFastCheckoutService payFastCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger<Program> logger) =>
{
    if (!httpContext.Request.HasFormContentType)
    {
        logger.LogWarning("PayFast ITN rejected: invalid content type.");
        await subscriptionLedgerService.RecordPayFastWebhookFailureAsync(
            formCollection: null,
            failureStage: "request-content-type",
            errorMessage: "PayFast ITN request did not contain form data.",
            cancellationToken: httpContext.RequestAborted);
        return Results.Ok();
    }

    var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
    var signatureValid = payFastCheckoutService.IsItnSignatureValid(form);
    var serverValidationPayload = payFastCheckoutService.BuildItnValidationPayload(form);
    var serverConfirmed = await payFastCheckoutService.ValidateServerConfirmationAsync(serverValidationPayload, httpContext.RequestAborted);
    var checksPassed = signatureValid && serverConfirmed;

    logger.LogInformation(
        "PayFast ITN received. valid={ChecksPassed}, signature_valid={SignatureValid}, server_confirmed={ServerConfirmed}, pf_payment_id={PayFastPaymentId}, payment_status={PaymentStatus}, m_payment_id={MerchantPaymentId}",
        checksPassed,
        signatureValid,
        serverConfirmed,
        form["pf_payment_id"].ToString(),
        form["payment_status"].ToString(),
        form["m_payment_id"].ToString());

    if (!checksPassed)
    {
        logger.LogWarning(
            "PayFast ITN failed validation. pf_payment_id={PayFastPaymentId}, m_payment_id={MerchantPaymentId}",
            form["pf_payment_id"].ToString(),
            form["m_payment_id"].ToString());
        await subscriptionLedgerService.RecordPayFastWebhookFailureAsync(
            form,
            failureStage: ResolvePayFastValidationFailureStage(signatureValid, serverConfirmed),
            errorMessage: $"PayFast ITN validation failed. signature_valid={signatureValid}; server_confirmed={serverConfirmed}.",
            cancellationToken: httpContext.RequestAborted);
    }
    else
    {
        var persistResult = await subscriptionLedgerService.RecordPayFastEventAsync(form, httpContext.RequestAborted);
        if (!persistResult.IsSuccess)
        {
            logger.LogWarning(
                "PayFast subscription persistence failed. Error={Error} m_payment_id={MerchantPaymentId}",
                persistResult.ErrorMessage,
                form["m_payment_id"].ToString());
            await subscriptionLedgerService.RecordPayFastWebhookFailureAsync(
                form,
                failureStage: "subscription-persist",
                errorMessage: persistResult.ErrorMessage ?? "PayFast subscription could not be persisted.",
                cancellationToken: httpContext.RequestAborted);
        }
        else
        {
            if (string.Equals(form["payment_status"].ToString(), "COMPLETE", StringComparison.OrdinalIgnoreCase))
            {
                await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
                    "subscription",
                    form["m_payment_id"].ToString(),
                    "paid",
                    CancellationToken.None);
                await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
                    form["email_address"].ToString(),
                    form["custom_str2"].ToString(),
                    "paid",
                    CancellationToken.None);
                await httpContext.RequestServices
                    .GetRequiredService<IGratisSubscriberEmailSequenceService>()
                    .MarkPaidAsync(form["email_address"].ToString(), CancellationToken.None);
            }

            logger.LogInformation(
                "PayFast subscription persisted. subscription_id={SubscriptionId} m_payment_id={MerchantPaymentId}",
                persistResult.SubscriptionId,
                form["m_payment_id"].ToString());
        }
    }

    // Return 200 to avoid repeated retries; process failed validations via logs/monitoring.
    return Results.Ok();
}).DisableAntiforgery();

app.MapPost("/api/paystack/webhook", HandlePaystackWebhookAsync)
.DisableAntiforgery();

app.MapPost("/wp-admin/admin-ajax.php", async (
    HttpContext httpContext,
    PaystackCheckoutService paystackCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoreOrderService storeOrderService,
    IStoreOrderNotificationService storeOrderNotificationService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger<Program> logger) =>
{
    var action = httpContext.Request.Query["action"].ToString();
    if (!string.Equals(action, "pmpro_paystack_ipn", StringComparison.OrdinalIgnoreCase))
    {
        logger.LogWarning("Legacy WordPress admin-ajax webhook rejected: unsupported action={Action}.", action);
        return Results.NotFound();
    }

    logger.LogInformation("Legacy PMPro Paystack webhook endpoint received a request.");
    return await HandlePaystackWebhookAsync(
        httpContext,
        paystackCheckoutService,
        subscriptionLedgerService,
        storeOrderService,
        storeOrderNotificationService,
        abandonedCartRecoveryService,
        logger);
}).DisableAntiforgery();

app.MapGet("/api/auth/google/start", async (
    string? returnUrl,
    string? flowType,
    ISupabaseAuthService supabaseAuthService,
    IDataProtectionProvider dataProtectionProvider,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    var safeReturnUrl = GetSafeAuthReturnUrl(returnUrl);
    var callbackUri = BuildPublicAbsoluteUrl(siteOptions.Value, "/auth/callback");
    var useImplicitFlow = ShouldUseImplicitGoogleAuthFlow(flowType, httpContext.Request.Headers.UserAgent.ToString());

    var startResult = await supabaseAuthService.StartGoogleSignInAsync(
        callbackUri,
        useImplicitFlow,
        httpContext.RequestAborted);
    if (!startResult.IsSuccess ||
        startResult.RedirectUri is null ||
        (!useImplicitFlow && string.IsNullOrWhiteSpace(startResult.CodeVerifier)))
    {
        var errorPath = BuildGoogleAuthErrorRedirectPath("Kon nie Google-aanmelding begin nie. Probeer asseblief weer.");
        return Results.Redirect(errorPath);
    }

    var protector = dataProtectionProvider.CreateProtector(GooglePkceProtectorPurpose);
    var protectedState = protector.Protect(System.Text.Json.JsonSerializer.Serialize(new GooglePkceStateCookiePayload(
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(10),
        CodeVerifier: startResult.CodeVerifier ?? string.Empty,
        ReturnUrl: safeReturnUrl,
        UseImplicitFlow: useImplicitFlow)));

    httpContext.Response.Cookies.Append(
        GooglePkceCookieName,
        protectedState,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/auth/callback"
        });

    return Results.Redirect(startResult.RedirectUri.ToString());
});

app.MapGet("/api/auth/apple/start", async (
    string? returnUrl,
    ISupabaseAuthService supabaseAuthService,
    IDataProtectionProvider dataProtectionProvider,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    var safeReturnUrl = GetSafeAuthReturnUrl(returnUrl);
    var callbackUri = BuildPublicAbsoluteUrl(siteOptions.Value, "/auth/callback");

    var startResult = await supabaseAuthService.StartAppleSignInAsync(
        callbackUri,
        httpContext.RequestAborted);
    if (!startResult.IsSuccess ||
        startResult.RedirectUri is null ||
        string.IsNullOrWhiteSpace(startResult.CodeVerifier))
    {
        var errorPath = BuildGoogleAuthErrorRedirectPath("Kon nie Apple-aanmelding begin nie. Probeer asseblief weer.");
        return Results.Redirect(errorPath);
    }

    var protector = dataProtectionProvider.CreateProtector(GooglePkceProtectorPurpose);
    var protectedState = protector.Protect(System.Text.Json.JsonSerializer.Serialize(new GooglePkceStateCookiePayload(
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(10),
        CodeVerifier: startResult.CodeVerifier ?? string.Empty,
        ReturnUrl: safeReturnUrl,
        UseImplicitFlow: false,
        Provider: "apple")));

    httpContext.Response.Cookies.Append(
        GooglePkceCookieName,
        protectedState,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/auth/callback"
        });

    return Results.Redirect(startResult.RedirectUri.ToString());
});

app.MapGet("/auth/callback", async (
    string? code,
    string? error,
    ISupabaseAuthService supabaseAuthService,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    GratisSignupWelcomeEmailService welcomeEmails,
    IDataProtectionProvider dataProtectionProvider,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    ClearGooglePkceCookie(httpContext);

    GooglePkceStateCookiePayload? payload = null;
    if (httpContext.Request.Cookies.TryGetValue(GooglePkceCookieName, out var protectedCookie) &&
        !string.IsNullOrWhiteSpace(protectedCookie))
    {
        try
        {
            var callbackProtector = dataProtectionProvider.CreateProtector(GooglePkceProtectorPurpose);
            payload = System.Text.Json.JsonSerializer.Deserialize<GooglePkceStateCookiePayload>(callbackProtector.Unprotect(protectedCookie));
        }
        catch
        {
            return Results.Redirect(BuildGoogleAuthErrorRedirectPath("Kon nie jou aanmeldsessie verifieer nie. Probeer asseblief weer."));
        }
    }

    if (payload is null || payload.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
        (payload.Provider != "google" && payload.Provider != "apple"))
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath("Jou aanmeldsessie het verval. Probeer asseblief weer."));
    }

    var isApple = payload.Provider == "apple";
    var providerName = isApple ? "Apple" : "Google";
    if (!string.IsNullOrWhiteSpace(error))
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath(
            $"{providerName}-aanmelding het misluk. Probeer asseblief weer."));
    }

    SupabaseOAuthExchangeResult exchangeResult;
    string? requestedReturnUrl = null;

    if (!string.IsNullOrWhiteSpace(code))
    {
        if (payload is null ||
            payload.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
            payload.UseImplicitFlow ||
            string.IsNullOrWhiteSpace(payload.CodeVerifier))
        {
            return Results.Redirect(BuildGoogleAuthErrorRedirectPath($"Jou {providerName}-aanmeldsessie het verval. Probeer asseblief weer."));
        }

        requestedReturnUrl = payload.ReturnUrl;
        exchangeResult = isApple
            ? await supabaseAuthService.ExchangeAppleAuthCodeAsync(code, payload.CodeVerifier, httpContext.RequestAborted)
            : await supabaseAuthService.ExchangeGoogleAuthCodeAsync(code, payload.CodeVerifier, httpContext.RequestAborted);
    }
    else if (!isApple && HasImplicitGoogleAuthSession(httpContext.Request))
    {
        if (payload is null ||
            payload.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
            !payload.UseImplicitFlow)
        {
            return Results.Redirect(BuildGoogleAuthErrorRedirectPath($"Jou {providerName}-aanmeldsessie het verval. Probeer asseblief weer."));
        }

        requestedReturnUrl = payload.ReturnUrl;
        exchangeResult = await supabaseAuthService.ExchangeGoogleImplicitSessionAsync(
            BuildPublicAbsoluteRequestUri(siteOptions.Value, httpContext.Request),
            httpContext.RequestAborted);
    }
    else
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath($"{providerName}-aanmelding kon nie bevestig word nie. Probeer asseblief weer."));
    }

    if (!exchangeResult.IsSuccess || string.IsNullOrWhiteSpace(exchangeResult.UserEmail))
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath(exchangeResult.ErrorMessage ?? $"{providerName}-aanmelding het misluk. Probeer asseblief weer."));
    }

    var signedInEmail = exchangeResult.UserEmail;
    var profileBeforeSignIn = await subscriptionLedgerService.GetSubscriberProfileAsync(
        signedInEmail, httpContext.RequestAborted);
    var isNewSubscriber = SubscriberProfile.IsFirstSignIn(profileBeforeSignIn);
    var profileStored = await subscriptionLedgerService.UpsertSubscriberProfileAsync(
        signedInEmail,
        exchangeResult.FirstName,
        exchangeResult.LastName,
        exchangeResult.DisplayName,
        null,
        cancellationToken: httpContext.RequestAborted);
    var gratisProvisioned = await subscriptionLedgerService.EnsureGratisAccessAsync(
        signedInEmail,
        exchangeResult.FirstName,
        exchangeResult.LastName,
        exchangeResult.DisplayName,
        null,
        cancellationToken: httpContext.RequestAborted);

    if (!profileStored || !gratisProvisioned)
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath(
            "Kon nie jou gratis toegang nou aktiveer nie. Probeer asseblief weer."));
    }

    var signInCookieResult = await SignInUserAsync(httpContext, signedInEmail, authSessionService, adminManagementService, subscriptionLedgerService, httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Redirect(BuildGoogleAuthErrorRedirectPath(signInCookieResult.ErrorMessage));
    }

    var redirectPath = GetSafeAuthReturnUrl(requestedReturnUrl) ?? "/luister";

    if (isNewSubscriber && !redirectPath.StartsWith("/betaal/", StringComparison.OrdinalIgnoreCase))
    {
        await welcomeEmails.TryStartAsync(signedInEmail, marketingConsent: false, isNewGratisAccount: true,
            exchangeResult.FirstName, exchangeResult.LastName, httpContext.RequestAborted);
    }

    return Results.Redirect(isNewSubscriber
        ? ProfileAvatarCatalog.AfterFirstSignIn(redirectPath)
        : redirectPath);
});

app.MapGet("/api/mobile/auth/google/start", async (
    string? callback,
    ISupabaseAuthService supabaseAuthService,
    IDataProtectionProvider dataProtectionProvider,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    var useCustomSchemeCallback = IsMobileGoogleCustomSchemeCallback(callback);
    var callbackUri = BuildPublicAbsoluteUrl(siteOptions.Value, "/auth/mobile/google/callback");
    var startResult = await supabaseAuthService.StartGoogleSignInAsync(
        callbackUri,
        useImplicitFlow: false,
        httpContext.RequestAborted);
    if (!startResult.IsSuccess ||
        startResult.RedirectUri is null ||
        string.IsNullOrWhiteSpace(startResult.CodeVerifier))
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Kon nie Google-aanmelding begin nie. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    var protector = dataProtectionProvider.CreateProtector(GooglePkceProtectorPurpose);
    var protectedState = protector.Protect(JsonSerializer.Serialize(new GooglePkceStateCookiePayload(
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(10),
        CodeVerifier: startResult.CodeVerifier,
        ReturnUrl: null,
        UseImplicitFlow: false,
        UseMobileCustomSchemeCallback: useCustomSchemeCallback)));

    httpContext.Response.Cookies.Append(
        MobileGooglePkceCookieName,
        protectedState,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/auth/mobile/google/callback"
        });

    return Results.Redirect(startResult.RedirectUri.ToString());
});

app.MapGet("/auth/mobile/google/callback", async (
    string? code,
    string? error,
    string? error_description,
    ISupabaseAuthService supabaseAuthService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IDataProtectionProvider dataProtectionProvider,
    HttpContext httpContext) =>
{
    GooglePkceStateCookiePayload? payload = null;
    var hasProtectedCookie = httpContext.Request.Cookies.TryGetValue(MobileGooglePkceCookieName, out var protectedCookie) &&
        !string.IsNullOrWhiteSpace(protectedCookie);
    if (hasProtectedCookie)
    {
        try
        {
            var callbackProtector = dataProtectionProvider.CreateProtector(GooglePkceProtectorPurpose);
            payload = JsonSerializer.Deserialize<GooglePkceStateCookiePayload>(callbackProtector.Unprotect(protectedCookie!));
        }
        catch
        {
            payload = null;
        }
    }

    var useCustomSchemeCallback = payload?.UseMobileCustomSchemeCallback == true;
    ClearMobileGooglePkceCookie(httpContext);

    if (!string.IsNullOrWhiteSpace(error))
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(token: null, errorMessage: error_description, useCustomSchemeCallback));
    }

    if (string.IsNullOrWhiteSpace(code))
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Google-aanmelding kon nie bevestig word nie. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    if (!hasProtectedCookie)
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Jou Google-aanmeldsessie het verval. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    if (payload is null)
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Kon nie jou Google-aanmeldsessie verifieer nie. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    if (payload.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
        payload.UseImplicitFlow ||
        string.IsNullOrWhiteSpace(payload.CodeVerifier))
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Jou Google-aanmeldsessie het verval. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    var exchangeResult = await supabaseAuthService.ExchangeGoogleAuthCodeAsync(
        code,
        payload.CodeVerifier,
        httpContext.RequestAborted);
    if (!exchangeResult.IsSuccess || string.IsNullOrWhiteSpace(exchangeResult.UserEmail))
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(token: null, errorMessage: exchangeResult.ErrorMessage, useCustomSchemeCallback));
    }

    var signedInEmail = exchangeResult.UserEmail;
    var profileBeforeSignIn = await subscriptionLedgerService.GetSubscriberProfileAsync(
        signedInEmail, httpContext.RequestAborted);
    var isNewGratisAccount = SubscriberProfile.IsFirstSignIn(profileBeforeSignIn);

    var profileStored = await subscriptionLedgerService.UpsertSubscriberProfileAsync(
        signedInEmail,
        exchangeResult.FirstName,
        exchangeResult.LastName,
        exchangeResult.DisplayName,
        null,
        cancellationToken: httpContext.RequestAborted);
    var gratisProvisioned = await subscriptionLedgerService.EnsureGratisAccessAsync(
        signedInEmail,
        exchangeResult.FirstName,
        exchangeResult.LastName,
        exchangeResult.DisplayName,
        null,
        cancellationToken: httpContext.RequestAborted);

    if (!profileStored || !gratisProvisioned)
    {
        return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(
            token: null,
            errorMessage: "Kon nie jou gratis toegang nou aktiveer nie. Probeer asseblief weer.",
            useCustomSchemeCallback));
    }

    var tokenProtector = dataProtectionProvider.CreateProtector(MobileGoogleAuthTokenProtectorPurpose);
    var mobileToken = tokenProtector.Protect(JsonSerializer.Serialize(new MobileGoogleAuthTokenPayload(
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(2),
        Email: signedInEmail,
        IsNewGratisAccount: isNewGratisAccount,
        FirstName: exchangeResult.FirstName,
        LastName: exchangeResult.LastName,
        RequiresAvatarSelection: isNewGratisAccount)));

    return Results.Redirect(BuildMobileGoogleAuthCallbackUrl(mobileToken, errorMessage: null, useCustomSchemeCallback));
});

app.MapGet("/mobile-auth/google/callback", (HttpContext httpContext) =>
{
    return Results.Redirect(BuildMobileGoogleCustomSchemeCallbackUrl(httpContext.Request.QueryString));
});

app.MapGet("/auth/confirm", async (
    string? token_hash,
    string? type,
    string? next,
    ISupabaseAuthService supabaseAuthService,
    HttpContext httpContext) =>
{
    if (!string.Equals(type, "recovery", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Redirect(BuildPasswordRecoveryErrorRedirectPath("Die bevestiging-skakel word nie ondersteun nie. Probeer asseblief weer."));
    }

    if (string.IsNullOrWhiteSpace(token_hash))
    {
        return Results.Redirect(BuildPasswordRecoveryErrorRedirectPath("Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan."));
    }

    var exchangeResult = await supabaseAuthService.ExchangeRecoveryTokenHashAsync(
        token_hash,
        httpContext.RequestAborted);
    if (!exchangeResult.IsSuccess ||
        string.IsNullOrWhiteSpace(exchangeResult.AccessToken) ||
        string.IsNullOrWhiteSpace(exchangeResult.RefreshToken))
    {
        return Results.Redirect(BuildPasswordRecoveryErrorRedirectPath(
            exchangeResult.ErrorMessage ?? "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan."));
    }

    var recoveryPath = ResolvePasswordRecoveryRedirectPath(next);
    return Results.Redirect(BuildPasswordRecoverySessionRedirectPath(
        recoveryPath,
        exchangeResult.AccessToken!,
        exchangeResult.RefreshToken,
        "recovery"));
});

app.MapPost("/api/auth/login", async (
    AuthSignInApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    HttpContext httpContext) =>
{
    request = request with
    {
        Email = request.Email?.Trim() ?? string.Empty,
        Password = request.Password ?? string.Empty
    };

    var validationError = ValidateSignInRequest(request.Email, request.Password);
    if (validationError is not null)
    {
        AuthRequestDiagnosticsMiddleware.SetFailureReason(httpContext, "invalid_input");
        return Results.BadRequest(new { message = validationError });
    }

    var signInResult = await supabaseAuthService.SignInWithPasswordAsync(request.Email!, request.Password!, httpContext.RequestAborted);
    if (!signInResult.IsSuccess)
    {
        AuthRequestDiagnosticsMiddleware.SetFailureReason(httpContext, signInResult.DiagnosticReason);
        return signInResult.DiagnosticReason switch
        {
            "auth_unavailable" => Results.Json(new { message = "Die aanmelddiens is tydelik onbeskikbaar. Probeer asseblief weer." },
                statusCode: StatusCodes.Status503ServiceUnavailable),
            "rate_limited" => Results.Json(new { message = "Te veel aanmeldpogings. Wag asseblief 'n paar minute en probeer weer." },
                statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.BadRequest(new { message = signInResult.ErrorMessage ?? "Kon nie teken in nie. Probeer asseblief weer." })
        };
    }

    var signedInEmail = signInResult.UserEmail ?? request.Email!;
    var profileBeforeSignIn = await subscriptionLedgerService.GetSubscriberProfileAsync(
        signedInEmail, httpContext.RequestAborted);
    var signInCookieResult = await SignInUserAsync(httpContext, signedInEmail, authSessionService, adminManagementService, subscriptionLedgerService, httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Json(
            new { message = signInCookieResult.ErrorMessage ?? "Kon nie nou jou sessie begin nie. Probeer asseblief weer." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new
    {
        message = "Welkom terug! Jy is nou ingeteken.",
        redirectPath = SubscriberProfile.IsFirstSignIn(profileBeforeSignIn) ? ProfileAvatarCatalog.SelectionPath("/luister") : "/luister"
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/password-reset/request", async (
    AuthPasswordResetRequestApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    request = request with
    {
        Email = request.Email?.Trim() ?? string.Empty,
        ReturnUrl = request.ReturnUrl?.Trim()
    };

    var validationError = ValidatePasswordResetRequest(request.Email);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var safeReturnUrl = GetSafeAuthReturnUrl(request.ReturnUrl);
    var recoveryPath = safeReturnUrl is null
        ? "/herstel-wagwoord"
        : QueryHelpers.AddQueryString("/herstel-wagwoord", "returnUrl", safeReturnUrl);
    var redirectTo = BuildPublicAbsoluteUrl(siteOptions.Value, recoveryPath);
    var resetResult = await supabaseAuthService.SendPasswordResetEmailAsync(
        request.Email!,
        redirectTo,
        httpContext.RequestAborted);
    if (!resetResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = resetResult.ErrorMessage ?? "Kon nie nou 'n herstel-skakel stuur nie. Probeer asseblief weer."
        });
    }

    return Results.Ok(new
    {
        message = "As daardie e-pos by Schink geregistreer is, het ons vir jou 'n herstel-skakel gestuur."
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/password-reset/complete", async (
    AuthPasswordResetCompleteApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    HttpContext httpContext) =>
{
    request = request with
    {
        AccessToken = request.AccessToken?.Trim() ?? string.Empty,
        RefreshToken = request.RefreshToken?.Trim() ?? string.Empty,
        Password = request.Password ?? string.Empty
    };

    var validationError = ValidatePasswordResetCompletion(request);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var resetResult = await supabaseAuthService.UpdatePasswordAsync(
        request.AccessToken!,
        request.RefreshToken!,
        request.Password!,
        httpContext.RequestAborted);
    if (!resetResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = resetResult.ErrorMessage ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer."
        });
    }

    return Results.Ok(new
    {
        message = "Jou wagwoord is suksesvol opgedateer.",
        redirectPath = "/teken-in?reset=success"
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/password-change", async (
    AuthPasswordChangeApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    var currentEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    request = request with
    {
        CurrentPassword = request.CurrentPassword ?? string.Empty,
        NewPassword = request.NewPassword ?? string.Empty
    };

    var validationError = ValidatePasswordChangeRequest(currentEmail, request);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var changeResult = await supabaseAuthService.ChangePasswordAsync(
        currentEmail!,
        request.CurrentPassword!,
        request.NewPassword!,
        httpContext.RequestAborted);
    if (!changeResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = changeResult.ErrorMessage ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer."
        });
    }

    return Results.Ok(new
    {
        message = "Jou wagwoord is suksesvol verander."
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/email-change/request", async (
    AuthEmailChangeRequestApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    IDataProtectionProvider dataProtectionProvider,
    IOptions<SiteOptions> siteOptions,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    var currentEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;

    request = request with
    {
        NewEmail = request.NewEmail?.Trim() ?? string.Empty,
        CurrentPassword = request.CurrentPassword ?? string.Empty
    };

    var validationError = ValidateEmailChangeRequest(currentEmail, request);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var protector = dataProtectionProvider.CreateProtector(EmailChangeStateProtectorPurpose);
    var callbackState = protector.Protect(JsonSerializer.Serialize(new EmailChangeCallbackStatePayload(
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddHours(24),
        CurrentEmail: currentEmail!.Trim().ToLowerInvariant(),
        NewEmail: request.NewEmail!.Trim().ToLowerInvariant())));
    var callbackPath = QueryHelpers.AddQueryString(
        "/intekening-en-betaling",
        new Dictionary<string, string?>
        {
            ["emailChange"] = "complete",
            ["emailChangeState"] = callbackState
        });
    var redirectTo = BuildPublicAbsoluteUrl(siteOptions.Value, callbackPath);

    var changeResult = await supabaseAuthService.RequestEmailChangeAsync(
        currentEmail!,
        request.CurrentPassword!,
        request.NewEmail!,
        redirectTo,
        httpContext.RequestAborted);
    if (!changeResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = changeResult.ErrorMessage ?? "Kon nie nou jou e-posadres verander nie. Probeer asseblief weer."
        });
    }

    return Results.Ok(new
    {
        message = "Ons het 'n bevestiging-skakel vir jou e-posverandering gestuur. Volg asseblief die skakel(s) in jou inkassie om dit klaar te maak."
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/email-change/complete", async (
    AuthEmailChangeCompleteApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    IDataProtectionProvider dataProtectionProvider,
    HttpContext httpContext) =>
{
    request = request with
    {
        AccessToken = request.AccessToken?.Trim() ?? string.Empty,
        RefreshToken = request.RefreshToken?.Trim() ?? string.Empty,
        EmailChangeState = request.EmailChangeState?.Trim() ?? string.Empty
    };

    var validationError = ValidateEmailChangeCompletion(request);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var protector = dataProtectionProvider.CreateProtector(EmailChangeStateProtectorPurpose);
    if (!TryReadEmailChangeCallbackState(request.EmailChangeState!, protector, out var callbackState))
    {
        return Results.BadRequest(new
        {
            message = "Die bevestiging-skakel is ongeldig of het verval. Probeer asseblief weer."
        });
    }

    if (callbackState!.ExpiresAtUtc <= DateTimeOffset.UtcNow)
    {
        return Results.BadRequest(new
        {
            message = "Die bevestiging-skakel het verval. Vra asseblief weer 'n nuwe e-posverandering aan."
        });
    }

    var currentEmail = callbackState.CurrentEmail.Trim().ToLowerInvariant();
    var newEmail = callbackState.NewEmail.Trim().ToLowerInvariant();
    var resolvedSession = await supabaseAuthService.ResolveUserSessionAsync(
        request.AccessToken!,
        request.RefreshToken!,
        httpContext.RequestAborted);
    if (!resolvedSession.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = resolvedSession.ErrorMessage ?? "Kon nie jou e-posbevestiging voltooi nie. Probeer asseblief weer."
        });
    }

    var resolvedEmail = resolvedSession.UserEmail?.Trim().ToLowerInvariant();
    if (string.IsNullOrWhiteSpace(resolvedEmail))
    {
        return Results.BadRequest(new
        {
            message = "Kon nie die bevestigde e-posadres uit Supabase lees nie. Probeer asseblief weer."
        });
    }

    if (string.Equals(resolvedEmail, currentEmail, StringComparison.OrdinalIgnoreCase))
    {
        return Results.Json(
            new
            {
                message = "Ons wag nog vir die finale bevestiging van jou nuwe e-posadres. Maak asseblief al die bevestiging-skakels in jou inkassie oop indien Supabase dit vra."
            },
            statusCode: StatusCodes.Status202Accepted);
    }

    if (!string.Equals(resolvedEmail, newEmail, StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new
        {
            message = "Die bevestigde e-posadres stem nie ooreen met die nuwe adres wat jy gekies het nie."
        });
    }

    var subscriberChangeResult = await subscriptionLedgerService.ChangeSubscriberEmailAsync(
        currentEmail,
        newEmail,
        httpContext.RequestAborted);
    if (!subscriberChangeResult.IsSuccess)
    {
        return Results.Json(
            new
            {
                message = subscriberChangeResult.ErrorMessage ?? "Jou e-pos is by Supabase bevestig, maar ons kon nie jou rekeningdata nou bywerk nie."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var adminEmailChanged = await adminManagementService.ChangeAdminEmailAsync(
        currentEmail,
        newEmail,
        httpContext.RequestAborted);
    if (!adminEmailChanged)
    {
        return Results.Json(
            new
            {
                message = "Jou e-pos is bevestig, maar ons kon nie al jou rekeningtoegang nou skuif nie. Probeer asseblief weer of kontak ons."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    await authSessionService.RevokeAllSessionsAsync(currentEmail, httpContext.RequestAborted);

    var signInCookieResult = await SignInUserAsync(httpContext, newEmail, authSessionService, adminManagementService, subscriptionLedgerService, httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Json(
            new
            {
                message = signInCookieResult.ErrorMessage ?? "Jou e-pos is bevestig, maar ons kon nie nou jou nuwe sessie begin nie."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new
    {
        message = "Jou e-posadres is suksesvol opgedateer.",
        redirectPath = "/intekening-en-betaling?emailChange=success"
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/signup", async (
    AuthSignUpApiRequest request,
    ISupabaseAuthService supabaseAuthService,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    GratisSignupWelcomeEmailService welcomeEmails,
    HttpContext httpContext) =>
{
    request = request with
    {
        FirstName = request.FirstName?.Trim() ?? string.Empty,
        LastName = request.LastName?.Trim() ?? string.Empty,
        DisplayName = request.DisplayName?.Trim() ?? string.Empty,
        Email = request.Email?.Trim() ?? string.Empty,
        MobileNumber = request.MobileNumber?.Trim() ?? string.Empty,
        Password = request.Password ?? string.Empty,
        SelectedTierCode = request.SelectedTierCode?.Trim(),
        DiscountCode = request.DiscountCode?.Trim(),
        ReferralCode = ReferralCodeRules.Normalize(request.ReferralCode)
    };

    var validationError = ValidateSignUpRequest(request);
    if (validationError is not null)
    {
        return Results.BadRequest(new { message = validationError });
    }

    var discountCodeApplied = false;
    SubscriptionCodeSignupPreviewResult? discountPreview = null;
    if (!string.IsNullOrWhiteSpace(request.DiscountCode))
    {
        discountPreview = await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
            request.DiscountCode,
            request.SelectedTierCode,
            httpContext.RequestAborted);
        if (!discountPreview.IsValid)
        {
            return Results.BadRequest(new
            {
                message = discountPreview.ErrorMessage ?? "Die kode kon nie gevalideer word nie."
            });
        }
    }

    var isDiscountedCheckout = discountPreview?.DiscountKind == SubscriptionDiscountKinds.Percentage;
    var checkoutPlan = discountPreview switch
    {
        null => PaymentPlanCatalog.FindByTierCode(request.SelectedTierCode),
        { DiscountKind: SubscriptionDiscountKinds.Percentage } => PaymentPlanCatalog.FindByTierCode(discountPreview.ResolvedTierCode),
        _ => null
    };
    if ((isDiscountedCheckout && checkoutPlan is null) || checkoutPlan is { IsAdminOnly: true })
    {
        return Results.BadRequest(new { message = "Kies asseblief 'n geldige betaalplan." });
    }

    var signUpResult = await supabaseAuthService.SignUpWithPasswordAsync(
        request.Email!,
        request.Password!,
        new SignUpProfileData(
            request.FirstName,
            request.LastName,
            request.DisplayName,
            request.MobileNumber,
            request.ReferralCode),
        httpContext.RequestAborted);
    if (!signUpResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = signUpResult.ErrorMessage ?? "Kon nie nou registreer nie. Probeer asseblief weer."
        });
    }

    var signInResult = await supabaseAuthService.SignInWithPasswordAsync(request.Email!, request.Password!, httpContext.RequestAborted);
    if (!signInResult.IsSuccess)
    {
        return Results.BadRequest(new
        {
            message = "Jou rekening is geskep. Bevestig asseblief jou e-posadres en teken daarna in."
        });
    }

    var signedInEmail = signInResult.UserEmail ?? request.Email!;
    var profileStored = await subscriptionLedgerService.UpsertSubscriberProfileAsync(
        signedInEmail,
        request.FirstName,
        request.LastName,
        request.DisplayName,
        request.MobileNumber,
        cancellationToken: httpContext.RequestAborted);
    var gratisProvisioned = await subscriptionLedgerService.EnsureGratisAccessAsync(
        signedInEmail,
        request.FirstName,
        request.LastName,
        request.DisplayName,
        request.MobileNumber,
        cancellationToken: httpContext.RequestAborted);

    if (!isDiscountedCheckout && !string.IsNullOrWhiteSpace(request.DiscountCode))
    {
        var applyResult = await subscriptionLedgerService.ApplySignupDiscountCodeAsync(
            signedInEmail,
            request.DiscountCode,
            request.SelectedTierCode,
            httpContext.RequestAborted);
        if (!applyResult.IsSuccess)
        {
            return Results.Json(
                new
                {
                    message = applyResult.ErrorMessage ?? "Jou rekening is geskep, maar ons kon nie die kode nou toepas nie."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        discountCodeApplied = true;
    }

    var signInCookieResult = await SignInUserAsync(httpContext, signedInEmail, authSessionService, adminManagementService, subscriptionLedgerService, httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Json(
            new { message = signInCookieResult.ErrorMessage ?? "Jou rekening is geskep, maar ons kon nie nou jou sessie begin nie. Probeer asseblief weer teken in." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var isNewGratisAccount = gratisProvisioned && string.IsNullOrWhiteSpace(request.SelectedTierCode) &&
        string.IsNullOrWhiteSpace(request.DiscountCode);
    await welcomeEmails.TryStartAsync(signedInEmail, request.MarketingConsent, isNewGratisAccount,
        request.FirstName, request.LastName, httpContext.RequestAborted);

    return Results.Ok(new
    {
        message = isDiscountedCheckout
            ? "Welkom! Jou rekening is geskep. Voltooi nou jou Paystack-betaling met die afslagkode."
            : discountCodeApplied
                ? "Welkom! Jou rekening is geskep, jou kode is toegepas en jy is nou ingeteken."
                : profileStored && gratisProvisioned
                    ? "Welkom! Jou rekening is geskep en jy is nou ingeteken."
                    : profileStored
                        ? "Welkom! Jou rekening is geskep en jy is nou ingeteken. Ons kon nie jou gratis toegang nou aktiveer nie, maar jy kan steeds probeer luister."
                        : gratisProvisioned
                            ? "Welkom! Jou rekening is geskep en jy is nou ingeteken. Ons kon nie al jou profielbesonderhede nou stoor nie."
                            : "Welkom! Jou rekening is geskep en jy is nou ingeteken. Ons kon nie al jou profiel- en gratis toegangbesonderhede nou voltooi nie.",
        redirectPath = ProfileAvatarCatalog.SignupPath(
            checkoutPlan, request.ReturnUrl, isDiscountedCheckout ? request.DiscountCode : null),
        codeApplied = discountCodeApplied
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/signup/discount-preview", async (
    SignupDiscountPreviewApiRequest request,
    ISubscriptionLedgerService subscriptionLedgerService,
    HttpContext httpContext) =>
{
    var preview = await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
        request.DiscountCode?.Trim(),
        request.SelectedTierCode?.Trim(),
        httpContext.RequestAborted);

    return Results.Ok(new
    {
        isValid = preview.IsValid,
        message = preview.Message ?? preview.ErrorMessage,
        errorMessage = preview.ErrorMessage,
        resolvedTierCode = preview.ResolvedTierCode,
        resolvedTierName = preview.ResolvedTierName,
        bypassesPayment = preview.BypassesPayment,
        discountKind = preview.DiscountKind,
        discountPercent = preview.DiscountPercent,
        discountDuration = preview.DiscountDuration,
        discountPaymentCount = preview.DiscountPaymentCount,
        originalAmountZar = preview.OriginalAmountZar,
        discountedAmountZar = preview.DiscountedAmountZar,
        durationDescription = preview.DurationDescription
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/account/discount-code/apply", async (
    SignupDiscountPreviewApiRequest request,
    ISubscriptionLedgerService subscriptionLedgerService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Json(
            new { message = "Teken asseblief in om hierdie kode te gebruik." },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.BadRequest(new { message = "Ons kon nie jou e-posadres lees nie. Teken asseblief weer in." });
    }

    var preview = await subscriptionLedgerService.PreviewSignupDiscountCodeAsync(
        request.DiscountCode?.Trim(),
        request.SelectedTierCode?.Trim(),
        httpContext.RequestAborted);
    if (!preview.IsValid ||
        !string.Equals(preview.DiscountKind, SubscriptionDiscountKinds.FreeAccess, StringComparison.Ordinal) ||
        !preview.BypassesPayment)
    {
        return Results.BadRequest(new { message = preview.ErrorMessage ?? "Hierdie kode kan nie hier toegepas word nie." });
    }

    var applyResult = await subscriptionLedgerService.ApplySignupDiscountCodeAsync(
        signedInEmail,
        request.DiscountCode?.Trim(),
        request.SelectedTierCode?.Trim(),
        httpContext.RequestAborted);
    if (!applyResult.IsSuccess)
    {
        return Results.Json(
            new { message = applyResult.ErrorMessage ?? "Kon nie die kode nou toepas nie." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    await httpContext.RequestServices
        .GetRequiredService<IGratisSubscriberEmailSequenceService>()
        .MarkPaidAsync(signedInEmail, httpContext.RequestAborted);

    return Results.Ok(new
    {
        message = applyResult.PaymentPauseApplied && applyResult.PauseEndsAtUtc is not null
            ? $"Jou kode is toegepas. Jou Paystack-betaling is tydelik gestop tot {applyResult.PauseEndsAtUtc.Value.ToLocalTime():d MMMM yyyy}."
            : applyResult.AccessEndsAtUtc is null
                ? "Jou kode is toegepas en jou toegang is nou aktief."
                : $"Jou kode is toegepas. Jou toegang is aktief tot {applyResult.AccessEndsAtUtc.Value.ToLocalTime():d MMMM yyyy}.",
        redirectPath = "/intekening-en-betaling?kode=toegepas",
        codeApplied = true,
        paymentPauseApplied = applyResult.PaymentPauseApplied,
        pauseEndsAtUtc = applyResult.PauseEndsAtUtc,
        resumeGraceEndsAtUtc = applyResult.ResumeGraceEndsAtUtc
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/auth/logout", async (HttpContext httpContext, IAuthSessionService authSessionService) =>
{
    await RevokeCurrentUserSessionAsync(httpContext, authSessionService);
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { message = "Jy is nou afgeteken." });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapGet("/teken-uit", async (HttpContext httpContext, IAuthSessionService authSessionService) =>
{
    await RevokeCurrentUserSessionAsync(httpContext, authSessionService);
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/");
}).RequireRateLimiting("auth-submit");

app.MapPost("/api/stories/{slug}/view", async (
    string slug,
    StoryViewTrackApiRequest request,
    IStoryTrackingService storyTrackingService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!TryNormalizeStorySlug(slug, out var normalizedStorySlug))
    {
        return Results.BadRequest(new { message = "Ongeldige storie-identifiseerder." });
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var source = NormalizeStoryTrackingSource(request.Source, request.StoryPath);
    var storyPath = ResolveStoryTrackingPath(request.StoryPath, normalizedStorySlug, source);
    var referrerPath = ResolveOptionalTrackingPath(request.ReferrerPath);

    var tracked = await storyTrackingService.RecordStoryViewAsync(
        signedInEmail,
        new StoryViewTrackingRequest(
            StorySlug: normalizedStorySlug,
            StoryPath: storyPath,
            Source: source,
            ReferrerPath: referrerPath),
        httpContext.RequestAborted);

    return Results.Ok(new { tracked });
}).RequireRateLimiting("story-tracking").DisableAntiforgery();

app.MapPost("/api/stories/{slug}/listen", async (
    string slug,
    StoryListenTrackApiRequest request,
    IStoryTrackingService storyTrackingService,
    IUserNotificationService userNotificationService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!TryNormalizeStorySlug(slug, out var normalizedStorySlug))
    {
        return Results.BadRequest(new { message = "Ongeldige storie-identifiseerder." });
    }

    if (!Guid.TryParse(request.SessionId, out var sessionId))
    {
        return Results.BadRequest(new { message = "Ongeldige sessie-identifiseerder." });
    }

    var listenedSeconds = NormalizeListenSeconds(request.ListenedSeconds);
    if (listenedSeconds <= 0)
    {
        return Results.Ok(new { tracked = false });
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var source = NormalizeStoryTrackingSource(request.Source, request.StoryPath);
    var storyPath = ResolveStoryTrackingPath(request.StoryPath, normalizedStorySlug, source);
    var eventType = NormalizeStoryListenEventType(request.EventType);

    var tracked = await storyTrackingService.RecordStoryListenAsync(
        signedInEmail,
        new StoryListenTrackingRequest(
            StorySlug: normalizedStorySlug,
            StoryPath: storyPath,
            SessionId: sessionId,
            EventType: eventType,
            ListenedSeconds: listenedSeconds,
            PositionSeconds: NormalizeOptionalSeconds(request.PositionSeconds),
            DurationSeconds: NormalizeOptionalDuration(request.DurationSeconds),
            Source: source,
            IsCompleted: request.IsCompleted ?? false),
        httpContext.RequestAborted);

    var notificationSyncResult = tracked
        ? await userNotificationService.SyncCharacterUnlockNotificationsAsync(
            signedInEmail,
            normalizedStorySlug,
            httpContext.RequestAborted)
        : new NotificationSyncResult(0);

    return Results.Ok(new
    {
        tracked,
        newNotificationsCreated = notificationSyncResult.CreatedCount
    });
}).RequireRateLimiting("story-tracking").DisableAntiforgery();

app.MapPost("/api/oortjies/click", async (
    OortjiesClickTrackApiRequest request,
    IEngagementTrackingService engagementTrackingService,
    HttpContext httpContext) =>
{
    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var tracked = await engagementTrackingService.RecordOortjiesClickAsync(
        signedInEmail,
        ResolveOptionalTrackingPath(request.PagePath) ?? "/luister",
        NormalizeOortjiesClickSide(request.Side),
        httpContext.RequestAborted);

    return Results.Ok(new { tracked });
}).RequireRateLimiting("story-tracking").DisableAntiforgery();

app.MapGet("/api/mobile/push/status", (IOptions<MobilePushOptions> options, HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false)) return Results.Unauthorized();
    return Results.Ok(new { apnsEnabled = options.Value.Supports("apns"), fcmEnabled = options.Value.Supports("fcm") });
});

app.MapPost("/api/mobile/push/register", async (
    MobilePushRegistrationRequest request, SupabaseMobilePushStore store,
    IOptions<MobilePushOptions> options, HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false)) return Results.Unauthorized();
    if (!IsMobileAppRequest(httpContext) || !IsLikelySameSiteRequest(httpContext)) return Results.Forbid();
    if (!request.IsValid) return Results.BadRequest(new { message = "Ongeldige toestelregistrasie." });
    if (!options.Value.Supports(request.Platform)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    var email = httpContext.User.FindFirst(ClaimTypes.Email)?.Value ?? httpContext.User.Identity?.Name;
    if (string.IsNullOrWhiteSpace(email)) return Results.Unauthorized();
    try
    {
        var registrationId = await store.RegisterAsync(email, request, httpContext.RequestAborted);
        return Results.Ok(new { registrationId });
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/mobile/push/unregister", async (
    MobilePushRevocationRequest request, SupabaseMobilePushStore store, HttpContext httpContext) =>
{
    if (!IsMobileAppRequest(httpContext) || !IsLikelySameSiteRequest(httpContext)) return Results.Forbid();
    if (!request.IsValid) return Results.BadRequest(new { message = "Ongeldige toestelregistrasie." });
    try
    {
        // Capability-based revocation remains possible after the login cookie expires.
        await store.UnregisterAsync(request, httpContext.RequestAborted);
        return Results.Ok(new { unregistered = true });
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapGet("/api/notifications", async (
    IUserNotificationService userNotificationService,
    int? limit,
    DateTimeOffset? before,
    bool? history,
    bool? summary,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var notificationPage = summary == true
        ? await userNotificationService.GetNotificationSummaryAsync(signedInEmail, httpContext.RequestAborted)
        : await userNotificationService.GetNotificationsAsync(
            signedInEmail, limit ?? 10, before, history ?? false, httpContext.RequestAborted);

    return Results.Ok(new
    {
        count = notificationPage.Notifications.Count,
        unreadCount = notificationPage.UnreadCount,
        hasMore = notificationPage.HasMore,
        hasHistory = notificationPage.HasHistory,
        notifications = notificationPage.Notifications.Select(notification => new
        {
            id = notification.NotificationId,
            type = notification.NotificationType,
            title = notification.Title,
            body = notification.Body,
            imagePath = notification.ImagePath,
            imageAlt = notification.ImageAlt,
            href = notification.Href,
            createdAt = notification.CreatedAtUtc,
            isRead = notification.IsRead,
            isCleared = notification.IsCleared
        })
    });
});

app.MapPost("/api/notifications/read-all", async (
    IUserNotificationService userNotificationService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var markedCount = await userNotificationService.MarkAllNotificationsReadAsync(
        signedInEmail,
        httpContext.RequestAborted);

    return Results.Ok(new
    {
        markedCount
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/notifications/{notificationId:guid}/read", async (
    Guid notificationId,
    IUserNotificationService userNotificationService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var marked = await userNotificationService.MarkNotificationReadAsync(
        signedInEmail,
        notificationId,
        httpContext.RequestAborted);

    return Results.Ok(new
    {
        marked
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/notifications/clear", async (
    IUserNotificationService userNotificationService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var clearedCount = await userNotificationService.ClearNotificationsAsync(
        signedInEmail,
        httpContext.RequestAborted);

    return Results.Ok(new
    {
        clearedCount
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/notifications/{notificationId:guid}/clear", async (
    Guid notificationId,
    IUserNotificationService userNotificationService,
    HttpContext httpContext) =>
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Unauthorized();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var cleared = await userNotificationService.ClearNotificationAsync(
        signedInEmail,
        notificationId,
        httpContext.RequestAborted);

    return Results.Ok(new
    {
        cleared
    });
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapGet("/api/search/suggest", async (
    string? q,
    int? limit,
    IStoryCatalogService storyCatalogService,
    IBlogCatalogService blogCatalogService,
    HttpContext httpContext) =>
{
    var query = (q ?? string.Empty).Trim();
    if (query.Length < 2)
    {
        return Results.Ok(new { query, results = Array.Empty<object>() });
    }

    var resultLimit = Math.Clamp(limit ?? 8, 1, 12);

    var freeStoriesTask = storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted);
    var luisterStoriesTask = storyCatalogService.GetLuisterStoriesAsync(httpContext.RequestAborted);
    var blogPostsTask = blogCatalogService.GetPublishedPostsAsync(httpContext.RequestAborted);
    await Task.WhenAll(freeStoriesTask, luisterStoriesTask, blogPostsTask);

    var candidates = BuildSearchStaticCandidates()
        .Concat(freeStoriesTask.Result.Select(story => new SearchSiteCandidate(
            Title: story.Title,
            Description: story.Description,
            Url: $"/luister/{Uri.EscapeDataString(story.Slug)}",
            Kind: "Gratis storie",
            Keywords: "gratis luister kinders afrikaans oudiostorie",
            ThumbnailPath: story.ThumbnailPath,
            IsSitePage: false)))
        .Concat(luisterStoriesTask.Result.Select(story => new SearchSiteCandidate(
            Title: story.Title,
            Description: story.Description,
            Url: $"/luister/{Uri.EscapeDataString(story.Slug)}",
            Kind: "Alle stories",
            Keywords: "luister stories intekening afrikaans oudiostorie",
            ThumbnailPath: story.ThumbnailPath,
            IsSitePage: false)))
        .Concat(blogPostsTask.Result.Select(post => new SearchSiteCandidate(
            Title: post.Title,
            Description: post.Summary,
            Url: $"/blog/{Uri.EscapeDataString(post.Slug)}",
            Kind: "Blog",
            Keywords: BuildBlogSearchKeywords(post),
            ThumbnailPath: post.FeaturedImageUrl ?? StoryItem.PlaceholderImagePath,
            IsSitePage: false)));

    var results = SearchSiteCandidates(candidates, query)
        .Take(resultLimit)
        .Select(result => new
        {
            title = result.Title,
            url = result.Url,
            kind = result.Kind,
            thumbnailPath = result.ThumbnailPath
        })
        .ToArray();

    return Results.Ok(new { query, results });
}).DisableAntiforgery();

app.MapGet("/blog/rss.xml", async (IBlogCatalogService blogCatalogService, HttpContext httpContext) =>
{
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    var posts = await blogCatalogService.GetPublishedPostsAsync(httpContext.RequestAborted);
    var feedDocument = BuildBlogRssDocument(httpContext.Request, posts);
    return Results.Content(feedDocument, "application/rss+xml; charset=utf-8", Encoding.UTF8);
});

app.MapGet("/api/mobile/session", async (
    HttpContext httpContext,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService) =>
{
    httpContext.Response.Headers.CacheControl = "private, no-store";
    var session = await BuildMobileSessionResponseAsync(
        httpContext,
        subscriptionLedgerService,
        storyFavoriteService);

    return Results.Ok(session);
}).DisableAntiforgery();

app.MapGet("/api/mobile/plans", () =>
{
    var plans = PaymentPlanCatalog.MobileStorePlans
        .Select(plan => new MobilePlanResponse(
            ProductId: plan.StoreProductId,
            Slug: plan.Slug,
            Name: plan.Name,
            Description: plan.ItemDescription,
            Amount: plan.Amount,
            BillingPeriodMonths: plan.BillingPeriodMonths))
        .ToArray();

    return Results.Ok(new MobilePlansResponse(plans));
}).DisableAntiforgery();

app.MapPost("/api/mobile/store/entitlement", async (
    HttpContext httpContext,
    MobileStorePurchaseRequest? request,
    MobileStoreEntitlementService mobileStoreEntitlementService) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Unauthorized();
    }

    var entitlement = await mobileStoreEntitlementService.VerifyAndRecordAsync(
        signedInEmail,
        request,
        httpContext.RequestAborted);
    return Results.Ok(entitlement);
}).DisableAntiforgery();

app.MapPost("/api/mobile/auth/google/complete", async (
    HttpContext httpContext,
    MobileGoogleAuthCompleteRequest request,
    IDataProtectionProvider dataProtectionProvider,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService,
    GratisSignupWelcomeEmailService welcomeEmails) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (string.IsNullOrWhiteSpace(request.Token))
    {
        return Results.BadRequest(new { message = "Google-aanmelding kon nie bevestig word nie. Probeer asseblief weer." });
    }

    MobileGoogleAuthTokenPayload? payload;
    try
    {
        var protector = dataProtectionProvider.CreateProtector(MobileGoogleAuthTokenProtectorPurpose);
        payload = JsonSerializer.Deserialize<MobileGoogleAuthTokenPayload>(protector.Unprotect(request.Token));
    }
    catch
    {
        return Results.BadRequest(new { message = "Google-aanmelding kon nie bevestig word nie. Probeer asseblief weer." });
    }

    if (payload is null ||
        payload.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
        string.IsNullOrWhiteSpace(payload.Email))
    {
        return Results.BadRequest(new { message = "Jou Google-aanmeldsessie het verval. Probeer asseblief weer." });
    }

    var signInCookieResult = await SignInUserAsync(
        httpContext,
        payload.Email,
        authSessionService,
        adminManagementService,
        subscriptionLedgerService,
        httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Json(
            new { message = signInCookieResult.ErrorMessage ?? "Kon nie nou jou sessie begin nie. Probeer asseblief weer." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    await welcomeEmails.TryStartAsync(
        payload.Email, request.MarketingConsent, payload.IsNewGratisAccount, payload.FirstName, payload.LastName,
        httpContext.RequestAborted);

    var session = await BuildMobileSessionResponseAsync(
        httpContext,
        subscriptionLedgerService,
        storyFavoriteService);

    return Results.Ok(new MobileGoogleAuthCompleteResponse("Welkom terug! Jy is nou ingeteken.", session, payload.RequiresAvatarSelection));
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/mobile/auth/apple/complete", async (
    HttpContext httpContext,
    MobileAppleAuthCompleteRequest request,
    ISupabaseAuthService supabaseAuthService,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService,
    GratisSignupWelcomeEmailService welcomeEmails) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (string.IsNullOrWhiteSpace(request.IdentityToken) ||
        string.IsNullOrWhiteSpace(request.Nonce))
    {
        return Results.BadRequest(new { message = "Apple aanmelding kon nie bevestig word nie. Probeer asseblief weer." });
    }

    var exchangeResult = await supabaseAuthService.ExchangeAppleIdentityTokenAsync(
        request.IdentityToken,
        request.Nonce,
        httpContext.RequestAborted);
    if (!exchangeResult.IsSuccess || string.IsNullOrWhiteSpace(exchangeResult.UserEmail))
    {
        return Results.BadRequest(new
        {
            message = exchangeResult.ErrorMessage ?? "Apple aanmelding het misluk. Probeer asseblief weer."
        });
    }

    var signedInEmail = exchangeResult.UserEmail;
    var existingProfile = await subscriptionLedgerService.GetSubscriberProfileAsync(
        signedInEmail,
        httpContext.RequestAborted);
    var isNewGratisAccount = SubscriberProfile.IsFirstSignIn(existingProfile);
    var firstName = TrimOrNull(request.FirstName) ?? existingProfile?.FirstName;
    var lastName = TrimOrNull(request.LastName) ?? existingProfile?.LastName;
    var displayName = TrimOrNull(request.DisplayName) ?? existingProfile?.DisplayName;

    var profileStored = await subscriptionLedgerService.UpsertSubscriberProfileAsync(
        signedInEmail,
        firstName,
        lastName,
        displayName,
        null,
        cancellationToken: httpContext.RequestAborted);
    var gratisProvisioned = await subscriptionLedgerService.EnsureGratisAccessAsync(
        signedInEmail,
        firstName,
        lastName,
        displayName,
        null,
        cancellationToken: httpContext.RequestAborted);

    if (!profileStored || !gratisProvisioned)
    {
        return Results.Json(
            new { message = "Kon nie jou gratis toegang nou aktiveer nie. Probeer asseblief weer." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var signInCookieResult = await SignInUserAsync(
        httpContext,
        signedInEmail,
        authSessionService,
        adminManagementService,
        subscriptionLedgerService,
        httpContext.RequestServices.GetRequiredService<IWordPressMigrationService>());
    if (!signInCookieResult.IsSuccess)
    {
        return Results.Json(
            new { message = signInCookieResult.ErrorMessage ?? "Kon nie nou jou sessie begin nie. Probeer asseblief weer." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    await welcomeEmails.TryStartAsync(
        signedInEmail, request.MarketingConsent, isNewGratisAccount, firstName, lastName,
        httpContext.RequestAborted);

    var session = await BuildMobileSessionResponseAsync(
        httpContext,
        subscriptionLedgerService,
        storyFavoriteService);

    return Results.Ok(new MobileAppleAuthCompleteResponse("Welkom terug! Jy is nou ingeteken.", session, isNewGratisAccount));
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/mobile/profile", async (
    HttpContext httpContext,
    MobileProfileUpdateRequest request,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Unauthorized();
    }

    var firstName = TrimOrNull(request.FirstName);
    var lastName = TrimOrNull(request.LastName);
    var displayName = TrimOrNull(request.DisplayName);
    var mobileNumber = TrimOrNull(request.MobileNumber);

    if (string.IsNullOrWhiteSpace(firstName))
    {
        return Results.BadRequest(new { message = "Naam is nodig." });
    }

    if (firstName.Length > 80 ||
        (lastName?.Length ?? 0) > 80 ||
        (displayName?.Length ?? 0) > 120)
    {
        return Results.BadRequest(new { message = "Profiel besonderhede is te lank." });
    }

    if (!string.IsNullOrWhiteSpace(mobileNumber) && !IsValidMobileNumber(mobileNumber))
    {
        return Results.BadRequest(new { message = "Gebruik asseblief 'n geldige selfoonnommer." });
    }

    var existingProfile = await subscriptionLedgerService.GetSubscriberProfileAsync(
        signedInEmail,
        httpContext.RequestAborted);
    var updated = await subscriptionLedgerService.UpsertSubscriberProfileAsync(
        signedInEmail,
        firstName,
        lastName,
        displayName,
        mobileNumber,
        existingProfile?.ProfileImageUrl,
        existingProfile?.ProfileImageObjectKey,
        existingProfile?.ProfileImageContentType,
        httpContext.RequestAborted);

    if (!updated)
    {
        return Results.BadRequest(new { message = "Kon nie jou profiel opdateer nie." });
    }

    var session = await BuildMobileSessionResponseAsync(
        httpContext,
        subscriptionLedgerService,
        storyFavoriteService);

    return Results.Ok(new MobileProfileUpdateResponse("Profiel opgedateer.", session));
}).DisableAntiforgery();

app.MapPost("/api/mobile/profile/avatar", async (
    HttpContext httpContext,
    MobileAvatarSelectionRequest request,
    ISubscriberAvatarService avatarService) =>
{
    if (!IsMobileAppRequest(httpContext) || !IsLikelySameSiteRequest(httpContext))
        return Results.Forbid();

    return await ProfileAvatarEndpoints.SaveMobileAsync(httpContext, request, avatarService);
}).RequireAuthorization().RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapPost("/api/mobile/account/delete", async (
    HttpContext httpContext,
    MobileAccountDeletionRequest request,
    ISubscriptionLedgerService subscriptionLedgerService,
    ISupabaseAuthService supabaseAuthService,
    IAuthSessionService authSessionService,
    ISubscriberAvatarStorageService subscriberAvatarStorageService) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Unauthorized();
    }

    if (!string.Equals(request.Confirmation?.Trim(), "VERWYDER", StringComparison.Ordinal))
    {
        return Results.BadRequest(new { message = "Bevestig asseblief die permanente rekeningverwydering." });
    }

    var currentPaidSubscription = await subscriptionLedgerService.GetCurrentPaidSubscriptionAsync(
        signedInEmail,
        httpContext.RequestAborted);
    if (currentPaidSubscription is { IsCancellationScheduled: false } &&
        (string.Equals(currentPaidSubscription.Provider, "paystack", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(currentPaidSubscription.Provider, "payfast", StringComparison.OrdinalIgnoreCase)))
    {
        var cancellation = await subscriptionLedgerService.CancelPaidSubscriptionAsync(
            signedInEmail,
            cancellationToken: httpContext.RequestAborted);
        if (!cancellation.IsSuccess)
        {
            return Results.Json(
                new
                {
                    message = cancellation.ErrorMessage ?? "Ons kon nie jou Schink-intekening stop voordat ons jou rekening verwyder nie. Probeer asseblief weer."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    var authDeletion = await supabaseAuthService.DeleteUserAsync(
        signedInEmail,
        httpContext.RequestAborted);
    if (!authDeletion.IsSuccess)
    {
        return Results.Json(
            new { message = authDeletion.ErrorMessage ?? "Kon nie jou aanmeldrekening nou verwyder nie." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var dataDeletion = await subscriptionLedgerService.DeleteAccountDataAsync(
        signedInEmail,
        httpContext.RequestAborted);
    if (!dataDeletion.IsSuccess)
    {
        return Results.Json(
            new { message = dataDeletion.ErrorMessage ?? "Kon nie jou rekeningdata nou verwyder nie." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (!string.IsNullOrWhiteSpace(dataDeletion.ProfileImageObjectKey))
    {
        await subscriberAvatarStorageService.DeleteObjectIfExistsAsync(
            dataDeletion.ProfileImageObjectKey,
            httpContext.RequestAborted);
    }

    await authSessionService.RevokeAllSessionsAsync(signedInEmail, httpContext.RequestAborted);
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

    return Results.Ok(new MobileAccountDeletionResponse(
        "Jou rekening en persoonlike data is permanent verwyder."));
}).RequireRateLimiting("auth-submit").DisableAntiforgery();

app.MapGet("/api/mobile/home", async (
    HttpContext httpContext,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService) =>
{
    var access = await ResolveMobileStoryAccessAsync(httpContext, subscriptionLedgerService);
    var newestStoriesTask = storyCatalogService.GetNewestTop10Async(httpContext.RequestAborted);
    var bibleStoriesTask = storyCatalogService.GetBibleStoriesAsync(httpContext.RequestAborted);
    var freeStoriesTask = storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted);
    await Task.WhenAll(newestStoriesTask, bibleStoriesTask, freeStoriesTask);

    return Results.Ok(new MobileHomeResponse(
        HeroTitle: "Afrikaanse stories vir klein harte",
        HeroSubtitle: "Luister saam na veilige, opbouende stories wat kinders en ouers versterk.",
        HeroImageUrl: ToAbsoluteUri(httpContext, "/branding/Schink_Stories_01.png"),
        LogoImageUrl: ToAbsoluteUri(httpContext, "/branding/schink-stories-logo-white.png"),
        NewestStories: newestStoriesTask.Result
            .Select(item => new MobileStoryPreview(
                item.Title,
                ToAbsoluteUri(httpContext, item.CoverPath),
                ToAbsoluteUri(httpContext, item.LinkPath)))
            .ToArray(),
        BibleStories: bibleStoriesTask.Result
            .Select(item => new MobileStoryPreview(
                item.Title,
                ToAbsoluteUri(httpContext, item.CoverPath),
                ToAbsoluteUri(httpContext, item.LinkPath)))
            .ToArray(),
        FreeStories: freeStoriesTask.Result
            .Select(story => BuildMobileStorySummary(httpContext, story, source: "gratis", isLocked: !access.CanPlay(story), isFavorite: false))
            .ToArray()));
}).DisableAntiforgery();

app.MapGet("/api/mobile/gratis", async (
    HttpContext httpContext,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService) =>
{
    var access = await ResolveMobileStoryAccessAsync(httpContext, subscriptionLedgerService);
    var freeStories = await storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted);
    return Results.Ok(new MobileStoryCollectionResponse(
        Title: "Gratis stories",
        Description: "Drie gratis stories vir jou gesin.",
        Stories: freeStories
            .Select(story => BuildMobileStorySummary(httpContext, story, source: "gratis", isLocked: !access.CanPlay(story), isFavorite: false))
            .ToArray()));
}).DisableAntiforgery();

app.MapGet("/api/mobile/luister", async (
    HttpContext httpContext,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService,
    ISubscriberPlaylistService subscriberPlaylists,
    Guid? visitId,
    bool compact = false,
    bool personalOnly = false) =>
{
    var signedInEmail = GetSignedInEmail(httpContext.User);
    httpContext.Response.Headers.CacheControl = "private, no-store";
    var personalSectionTask = SubscriberPlaylistPlayback.LoadMyStoriesSectionAsync(storyCatalogService, subscriberPlaylists,
        httpContext.User, httpContext.RequestAborted, coversOnly: compact || personalOnly, requireSuccess: personalOnly);
    if (personalOnly)
    {
        // This projection contains only personal playlist cards. It never sends story details.
        if (await personalSectionTask is not { } cards)
            return Results.Ok(new { Sections = Array.Empty<MobileLuisterSectionResponse>() });

        var section = new
        {
            Kind = StoryPlaylist.MyStoriesSystemKey,
            cards.Title,
            cards.SortOrder,
            Playlists = cards.PersonalPlaylists.Select(child => new
            {
                child.Slug,
                child.Title,
                PersonalPlaylistId = child.PlaylistId,
                ArtworkUrl = BuildMobilePlaylistArtworkUri(httpContext, child),
                CoverUrls = BuildPersonalCoverUrls(httpContext, child),
                BackdropUrl = BuildMobilePlaylistBackdropUri(httpContext, child),
                Stories = Array.Empty<MobileStorySummaryResponse>()
            })
        };
        return Results.Ok(new { Sections = new[] { section } });
    }

    var accessTask = ResolveMobileStoryAccessAsync(httpContext, subscriptionLedgerService);
    var favoriteSlugsTask = !string.IsNullOrWhiteSpace(signedInEmail)
        ? storyFavoriteService.GetFavoriteStorySlugsAsync(signedInEmail, cancellationToken: httpContext.RequestAborted)
        : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    var playlistsTask = storyCatalogService.GetLuisterPlaylistsAsync(signedInEmail, httpContext.RequestAborted);

    await Task.WhenAll(accessTask, favoriteSlugsTask, playlistsTask, personalSectionTask);

    var access = await accessTask;
    var favoriteSlugs = await favoriteSlugsTask;
    var favoriteSet = favoriteSlugs.ToHashSet(StringComparer.OrdinalIgnoreCase);

    var playlists = await playlistsTask;
    MobilePlaylistResponse MapPlaylist(StoryPlaylist playlist) =>
        BuildMobilePlaylistResponse(httpContext, playlist, access, favoriteSet);

    var displayPlaylists = playlists
        .Where(playlist => !IsMobileSpeellysteSystemPlaylist(playlist))
        .ToArray();
    var displayEntries = GratisPlaylistDisplayOrderPolicy.MoveGratisPlaylistNearTop(
        displayPlaylists.Select(playlist => (Source: playlist, Response: MapPlaylist(playlist))).ToArray(),
        !access.HasPaidSubscription,
        static entry => entry.Source.Slug);
    var mappedPlaylists = displayEntries.Select(entry => entry.Response).ToArray();
    var speellysteConfig = playlists.FirstOrDefault(IsMobileSpeellysteSystemPlaylist);
    var sections = displayEntries
        .Select(entry => new MobileLuisterSectionResponse(
            Kind: MobileLuisterSectionKinds.Playlist,
            Title: entry.Response.Title,
            SortOrder: entry.Source.SortOrder,
            Playlist: entry.Response,
            Playlists: Array.Empty<MobilePlaylistResponse>()))
        .ToList();
    var speellystePlaylists = SpeellysteCarouselOrderPolicy.Apply(
            displayEntries.Where(entry => entry.Source.IncludeInSpeellysteCarousel),
            speellysteConfig?.SpeellysteCarouselOrder,
            static entry => entry.Source.PlaylistId)
        .Select(entry => entry.Response)
        .ToArray();
    if (speellystePlaylists.Length > 0)
    {
        sections.Add(new MobileLuisterSectionResponse(
            Kind: MobileLuisterSectionKinds.Speellyste,
            Title: speellysteConfig is null || string.IsNullOrWhiteSpace(speellysteConfig.Title)
                ? "Speellyste"
                : speellysteConfig.Title.Trim(),
            SortOrder: speellysteConfig?.SortOrder ?? int.MinValue,
            Playlist: null,
            Playlists: speellystePlaylists));
    }

    if (await personalSectionTask is { } personal)
    {
        sections.Add(new MobileLuisterSectionResponse(StoryPlaylist.MyStoriesSystemKey, personal.Title, personal.SortOrder, null,
            personal.PersonalPlaylists.Select(child => MapPlaylist(child) with { PersonalPlaylistId = child.PlaylistId, CoverUrls = BuildPersonalCoverUrls(httpContext, child) }).ToArray()));
    }

    var orderedSections = sections
        .OrderBy(section => section.SortOrder)
        .ThenBy(section => section.Title, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    orderedSections = GratisPlaylistDisplayOrderPolicy.MoveGratisPlaylistNearTop(
            orderedSections,
            !access.HasPaidSubscription,
            static section => section.Playlist?.Slug)
        .ToArray();

    // Only the open Luister screen supplies a visit ID. Search and prefetch use the same catalogue.
    var isFirstVisit = visitId is Guid id && id != Guid.Empty && orderedSections.Length > 0 &&
        !string.IsNullOrWhiteSpace(signedInEmail) &&
        await subscriptionLedgerService.RecordFirstLuisterVisitAsync(signedInEmail, id, httpContext.RequestAborted);
    return Results.Ok(new MobileLuisterResponse(
        HasPaidSubscription: access.HasPaidSubscription,
        Playlists: compact ? Array.Empty<MobilePlaylistResponse>() : mappedPlaylists,
        Sections: orderedSections,
        FirstGratisVisitId: isFirstVisit && !access.HasPaidSubscription ? visitId : null));
}).DisableAntiforgery();

// The native library uses the same signed-in listener and playlist store as /my-stories.
var mobileLibrary = app.MapGroup("/api/mobile/my-stories");
mobileLibrary.AddEndpointFilter(async (context, next) =>
{
    var http = context.HttpContext;
    http.Response.Headers.CacheControl = "private, no-store";
    if (!IsMobileAppRequest(http) || !IsLikelySameSiteRequest(http)) return Results.Forbid();
    if (string.IsNullOrWhiteSpace(GetSignedInEmail(http.User))) return Results.Unauthorized();
    return await next(context);
});

mobileLibrary.MapGet("", async (HttpContext http, IStoryCatalogService catalog,
    IStoryTrackingService tracking, IStoryFavoriteService favorites, ISubscriberPlaylistService playlists,
    ISubscriptionLedgerService ledger) =>
{
    var email = GetSignedInEmail(http.User);
    var token = http.RequestAborted;
    var progress = tracking.GetUserStoryProgressAsync(email, token);
    var favoriteSlugs = favorites.GetFavoriteStorySlugsAsync(email, cancellationToken: token);
    var free = catalog.GetFreeStoriesAsync(token);
    var luister = catalog.GetLuisterStoriesAsync(token);
    var saved = playlists.GetPlaylistsAsync(cancellationToken: token, requestUser: http.User);
    var access = ResolveMobileStoryAccessAsync(http, ledger);
    await Task.WhenAll(progress, favoriteSlugs, free, luister, saved, access);

    var comparer = StringComparer.OrdinalIgnoreCase;
    var liked = favoriteSlugs.Result.ToHashSet(comparer);
    var luisterSlugs = luister.Result.Select(story => story.Slug).ToHashSet(comparer);
    var stories = luister.Result.Concat(free.Result).DistinctBy(story => story.Slug, comparer)
        .Select(story => BuildMobileStorySummary(http, story, luisterSlugs.Contains(story.Slug) ? "luister" : "gratis",
            !access.Result.CanPlay(story), liked.Contains(story.Slug)));
    return Results.Ok(new
    {
        Catalog = stories,
        PlaylistStorySlugs = luister.Result.Where(SupabaseSubscriberPlaylistService.IsAudioStory).Select(story => story.Slug),
        Progress = progress.Result.OrderByDescending(item => item.LastListenedAtUtc)
            .Select(item => new { item.StorySlug, item.IsCompleted, item.LastPositionSeconds, item.DurationSeconds, item.TotalListenedSeconds }),
        saved.Result.Playlists,
        PlaylistError = saved.Result.ErrorMessage
    });
});

mobileLibrary.MapGet("/playlists", async (HttpContext http, ISubscriberPlaylistService playlists) =>
{
    var result = await playlists.GetPlaylistsAsync(cancellationToken: http.RequestAborted, requestUser: http.User);
    return result.IsSuccess ? Results.Ok(result.Playlists) : Results.BadRequest(new { message = result.ErrorMessage });
});

mobileLibrary.MapGet("/playlists/{id:guid}", async (Guid id, HttpContext http, ISubscriberPlaylistService playlists,
    IStoryCatalogService catalog, ISubscriptionLedgerService ledger, IStoryFavoriteService favorites) =>
{
    var token = http.RequestAborted;
    var result = await playlists.GetPlaylistsAsync(id, token, http.User);
    if (!result.IsSuccess) return Results.BadRequest(new { message = result.ErrorMessage });
    if (result.Playlists.SingleOrDefault(p => p.PlaylistId == id) is not { } saved)
        return Results.Ok(new { playlist = (MobilePlaylistResponse?)null });

    var stories = catalog.GetLuisterStoriesAsync(token);
    var access = ResolveMobileStoryAccessAsync(http, ledger);
    var favoriteSlugs = favorites.GetFavoriteStorySlugsAsync(GetSignedInEmail(http.User)!, cancellationToken: token);
    await Task.WhenAll(stories, access, favoriteSlugs);
    var playlist = SubscriberPlaylistPlayback.BuildPlaylist(saved, await stories);
    var detail = BuildMobilePlaylistResponse(http, playlist, await access,
        (await favoriteSlugs).ToHashSet(StringComparer.OrdinalIgnoreCase)) with { PersonalPlaylistId = id };
    return Results.Ok(new { playlist = detail });
});

mobileLibrary.MapPost("/playlists/{id:guid}/stories/{slug}", async (Guid id, string slug, HttpContext http, ISubscriberPlaylistService playlists) =>
{
    var result = await playlists.AppendStoryAsync(id, slug, http.RequestAborted, http.User);
    return result.IsSuccess ? Results.Ok(result) : Results.BadRequest(new { message = result.ErrorMessage });
});

mobileLibrary.MapPost("/playlists", async (HttpContext http, MobilePersonalPlaylistRequest request, ISubscriberPlaylistService playlists) =>
{
    if (request.Title is null || request.StorySlugs is null || request.StorySlugs.Any(string.IsNullOrWhiteSpace))
        return Results.BadRequest(new { message = "Ongeldige speellys." });

    var result = await playlists.SavePlaylistAsync(request.PlaylistId, request.Title, request.StorySlugs,
        http.RequestAborted, http.User, request.ExpectedRevision);
    return result.IsSuccess ? Results.Ok(result.Playlist) : Results.BadRequest(new { message = result.ErrorMessage });
});

mobileLibrary.MapPost("/playlists/{id:guid}/delete", async (Guid id, HttpContext http, ISubscriberPlaylistService playlists) =>
    await playlists.DeletePlaylistAsync(id, http.RequestAborted, http.User)
        ? Results.NoContent()
        : Results.BadRequest(new { message = "Ons kon nie jou speellys verwyder nie. Probeer asseblief weer." }));

app.MapGet("/api/mobile/karakters", async (
    HttpContext httpContext,
    ICharacterCatalogService characterCatalogService,
    ICharacterTrackingService characterTrackingService,
    IStoryCatalogService storyCatalogService,
    IStoryTrackingService storyTrackingService,
    IAudioAccessService audioAccessService,
    IWebHostEnvironment environment) =>
{
    var signedInEmail = GetSignedInEmail(httpContext.User);
    var charactersTask = characterCatalogService.GetPublishedCharactersAsync(httpContext.RequestAborted);
    var freeStoriesTask = storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted);
    var luisterStoriesTask = storyCatalogService.GetLuisterStoriesAsync(httpContext.RequestAborted);
    var unlockProgressTask = TryLoadMobileCharacterUnlockProgressAsync(
        signedInEmail,
        characterTrackingService,
        storyTrackingService,
        httpContext.RequestAborted);

    await Task.WhenAll(charactersTask, freeStoriesTask, luisterStoriesTask, unlockProgressTask);

    var characters = charactersTask.Result
        .OrderBy(character => character.SortOrder)
        .ThenBy(character => character.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    var storyLookup = BuildMobileCharacterStoryLookup(freeStoriesTask.Result, luisterStoriesTask.Result);
    var unlockProgress = unlockProgressTask.Result;
    var unlockStates = CharacterUnlockEvaluator.EvaluateUnlockStates(
        characters,
        unlockProgress.ProgressLookup,
        unlockProgress.ProfileListenLookup);
    var characterCards = characters
        .Select((character, index) => BuildMobileCharacterCard(
            httpContext,
            character,
            storyLookup,
            unlockStates,
            index + 1,
            audioAccessService,
            environment))
        .ToArray();

    return Results.Ok(new MobileCharactersResponse(
        IsSignedIn: !string.IsNullOrWhiteSpace(signedInEmail),
        UnlockedCount: characterCards.Count(character => character.IsUnlocked),
        TotalCount: characterCards.Length,
        Characters: characterCards));
}).DisableAntiforgery();

app.MapPost("/api/mobile/karakters/{slug}/listen", async (
    string slug,
    MobileCharacterListenRequest request,
    HttpContext httpContext,
    ICharacterCatalogService characterCatalogService,
    ICharacterTrackingService characterTrackingService,
    IUserNotificationService userNotificationService) =>
{
    if (!IsMobileAppRequest(httpContext) || !IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Unauthorized();
    }

    var normalizedSlug = slug.Trim();
    var normalizedStreamSlug = request.StreamSlug?.Trim();
    if (string.IsNullOrWhiteSpace(normalizedSlug) || string.IsNullOrWhiteSpace(normalizedStreamSlug))
    {
        return Results.BadRequest(new { message = "Ongeldige karakterklank." });
    }

    var characters = await characterCatalogService.GetPublishedCharactersAsync(httpContext.RequestAborted);
    var character = characters.FirstOrDefault(candidate =>
        string.Equals(candidate.Slug, normalizedSlug, StringComparison.OrdinalIgnoreCase));
    var clip = character?.AudioClips.FirstOrDefault(candidate =>
        string.Equals(candidate.StreamSlug, normalizedStreamSlug, StringComparison.OrdinalIgnoreCase));
    if (character is null || clip is null)
    {
        return Results.NotFound();
    }

    var tracked = await characterTrackingService.RecordProfileListenAsync(
        signedInEmail,
        new CharacterProfileListenTrackingRequest(
            character.CharacterId,
            character.Slug,
            clip.StreamSlug,
            "profile"),
        httpContext.RequestAborted);
    var notificationSyncResult = tracked
        ? await userNotificationService.SyncCharacterUnlockNotificationsAsync(
            signedInEmail,
            cancellationToken: httpContext.RequestAborted)
        : new NotificationSyncResult(0);

    return Results.Ok(new
    {
        tracked,
        newNotificationsCreated = notificationSyncResult.CreatedCount
    });
}).RequireRateLimiting("story-tracking").DisableAntiforgery();

app.MapGet("/api/mobile/stories/{slug}", async (
    string slug,
    string? source,
    HttpContext httpContext,
    IStoryCatalogService storyCatalogService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService,
    IAudioAccessService audioAccessService,
    IVideoAccessService videoAccessService,
    IStoryMediaStorageService storyMediaStorageService,
    ICharacterCatalogService characterCatalogService,
    ICharacterTrackingService characterTrackingService,
    IStoryTrackingService storyTrackingService) =>
{
    var normalizedSource = string.Equals(source, "gratis", StringComparison.OrdinalIgnoreCase)
        ? "gratis"
        : "luister";
    var story = normalizedSource == "gratis"
        ? await storyCatalogService.FindFreeBySlugAsync(slug, httpContext.RequestAborted)
        : await storyCatalogService.FindAnyBySlugAsync(slug, httpContext.RequestAborted);

    if (story is null)
    {
        return Results.NotFound(new { message = "Storie nie gevind nie." });
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    var access = await ResolveMobileStoryAccessAsync(httpContext, subscriptionLedgerService);
    var isLocked = !access.CanPlay(story);
    var favoriteSlugs = !string.IsNullOrWhiteSpace(signedInEmail)
        ? await storyFavoriteService.GetFavoriteStorySlugsAsync(signedInEmail, cancellationToken: httpContext.RequestAborted)
        : Array.Empty<string>();
    var isFavorite = favoriteSlugs.Contains(story.Slug, StringComparer.OrdinalIgnoreCase);

    var relatedStories = normalizedSource == "gratis"
        ? await storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted)
        : await storyCatalogService.GetLuisterStoriesAsync(httpContext.RequestAborted);
    var orderedStories = relatedStories.ToArray();
    var currentIndex = Array.FindIndex(orderedStories, item => string.Equals(item.Slug, story.Slug, StringComparison.OrdinalIgnoreCase));
    var previousStory = currentIndex > 0 ? orderedStories[currentIndex - 1] : null;
    var nextStory = currentIndex >= 0 && currentIndex < orderedStories.Length - 1 ? orderedStories[currentIndex + 1] : null;
    var storyPath = normalizedSource == "gratis"
        ? $"/gratis/{Uri.EscapeDataString(story.Slug)}"
        : $"/luister/{Uri.EscapeDataString(story.Slug)}";
    var isVideoStory = string.Equals(story.StoryType, "video", StringComparison.OrdinalIgnoreCase);
    var audioUrl = isLocked || isVideoStory
        ? null
        : await ResolveMobileAudioUrlAsync(
            httpContext,
            story,
            audioAccessService,
            storyMediaStorageService,
            allowsGuestPlayback: !access.IsAuthenticated);
    var videoUrl = isLocked || !isVideoStory
        ? null
        : ToAbsoluteUri(httpContext, videoAccessService.CreateSignedVideoUrl(story.Slug, allowsGuestPlayback: !access.IsAuthenticated));
    var characterTiles = await BuildMobileStoryCharacterTilesAsync(
        httpContext,
        story,
        signedInEmail,
        characterCatalogService,
        characterTrackingService,
        storyTrackingService);

    return Results.Ok(new MobileStoryDetailResponse(
        Story: BuildMobileStorySummary(httpContext, story, normalizedSource, isLocked, isFavorite),
        AudioUrl: audioUrl,
        VideoUrl: videoUrl,
        ShareUrl: ToAbsoluteUri(httpContext, $"/luister/{Uri.EscapeDataString(story.Slug)}"),
        RequiresSubscription: isLocked,
        PreviousStory: previousStory is null ? null : BuildMobileStorySummary(httpContext, previousStory, normalizedSource, !access.CanPlay(previousStory), favoriteSlugs.Contains(previousStory.Slug, StringComparer.OrdinalIgnoreCase)),
        NextStory: nextStory is null ? null : BuildMobileStorySummary(httpContext, nextStory, normalizedSource, !access.CanPlay(nextStory), favoriteSlugs.Contains(nextStory.Slug, StringComparer.OrdinalIgnoreCase)),
        RelatedStories: Array.Empty<MobileStorySummaryResponse>(),
        Summary: story.Summary,
        Lessons: story.Lessons ?? Array.Empty<string>(),
        ValueTags: story.ValueTags ?? Array.Empty<string>(),
        ConversationQuestions: story.ConversationQuestions ?? Array.Empty<string>(),
        Characters: story.Characters ?? Array.Empty<string>(),
        CharacterTiles: characterTiles,
        YouTubeUrl: story.YouTubeUrl,
        TestQuestions: (story.TestQuestions ?? Array.Empty<StoryTestQuestion>())
            .Select(question => new MobileStoryTestQuestionResponse(
                question.Question,
                question.OptionA,
                question.OptionB,
                question.CorrectOption,
                question.OptionC))
            .ToArray(),
        LoginUrl: ToAbsoluteUri(httpContext, $"/teken-in?returnUrl={Uri.EscapeDataString(storyPath)}"),
        PlansUrl: ToAbsoluteUri(httpContext, $"/opsies?returnUrl={Uri.EscapeDataString(storyPath)}")));
}).DisableAntiforgery();

app.MapGet("/api/mobile/meer-oor-ons", (HttpContext httpContext) =>
{
    var blocks = new[]
    {
        new MobileContentBlockResponse("hero", "Bou karakter - een storie op 'n slag.", "Ons hoop om vir gesinne 'n veilige plek te bied waar hulle stories kan ontdek wat kinders en ouers versterk.", ToAbsoluteUri(httpContext, "/branding/Schink_Die_Ware_Wenner_Schink_Stories_600x600.png")),
        new MobileContentBlockResponse("founder", "Martin Schwella", "Stigter, Schink", ToAbsoluteUri(httpContext, "/branding/Matin-Profile-Photo.webp")),
        new MobileContentBlockResponse("promise", "Ons Belofte aan Ouer & Kind", "Schink Stories is veilig, opbouend en geskik vir enige ouderdom.", ToAbsoluteUri(httpContext, "/branding/Panda.webp")),
        new MobileContentBlockResponse("who-we-are", "Wie ons is", "Ons is Martin & Simone en ons glo in stories wat motiveer, leer en inspireer.", ToAbsoluteUri(httpContext, "/branding/Schwella.webp"))
    };

    return Results.Ok(new MobileAboutResponse(blocks));
}).DisableAntiforgery();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/dev/ui-error", (UiErrorDiagnosticsStore diagnosticsStore, string? contains) =>
    {
        var entry = diagnosticsStore.GetLatest(contains);
        return Results.Json(entry is null
            ? new { found = false }
            : new
            {
                found = true,
                occurredAtUtc = entry.OccurredAtUtc,
                category = entry.Category,
                level = entry.Level,
                message = entry.Message,
                exception = entry.ExceptionText
            });
    }).DisableAntiforgery();
}

app.MapPost("/api/mobile/stories/{slug}/favorite", async (
    string slug,
    MobileFavoriteMutationRequest request,
    HttpContext httpContext,
    IStoryFavoriteService storyFavoriteService) =>
{
    if (!IsMobileAppRequest(httpContext))
    {
        return Results.Forbid();
    }

    if (!IsLikelySameSiteRequest(httpContext))
    {
        return Results.Forbid();
    }

    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return Results.Unauthorized();
    }

    if (!TryNormalizeStorySlug(slug, out var normalizedStorySlug))
    {
        return Results.BadRequest(new { message = "Ongeldige storie-identifiseerder." });
    }

    var normalizedSource = string.Equals(request.Source, "gratis", StringComparison.OrdinalIgnoreCase)
        ? "gratis"
        : "luister";
    var storyPath = $"/luister/{Uri.EscapeDataString(normalizedStorySlug)}";
    var isFavorite = await storyFavoriteService.SetStoryFavoriteAsync(
        signedInEmail,
        new StoryFavoriteMutationRequest(
            StorySlug: normalizedStorySlug,
            StoryPath: storyPath,
            Source: normalizedSource,
            IsFavorite: request.IsFavorite,
            PlaylistSlug: request.PlaylistSlug),
        httpContext.RequestAborted);

    return Results.Ok(new { isFavorite });
}).DisableAntiforgery();

app.MapPost("/api/contact", async (ContactApiRequest request, IContactEmailService contactEmailService, IContactFormProtectionService protectionService, HttpContext httpContext) =>
{
    request = request with
    {
        Name = request.Name?.Trim() ?? string.Empty,
        Email = request.Email?.Trim() ?? string.Empty,
        Subject = request.Subject?.Trim() ?? string.Empty,
        Message = request.Message?.Trim() ?? string.Empty,
        Website = request.Website?.Trim() ?? string.Empty
    };

    if (!string.IsNullOrWhiteSpace(request.Website))
    {
        return Results.Ok(new { message = "Dankie! Jou boodskap is gestuur." });
    }

    var validationErrors = ValidateContactRequest(request);
    if (validationErrors.Count > 0)
    {
        return Results.ValidationProblem(validationErrors);
    }

    var clientId = httpContext.Connection.RemoteIpAddress?.ToString() ?? request.Email.ToLowerInvariant();
    if (!protectionService.TryValidateSubmission(clientId, request.Email, request.Subject, request.Message, out var protectionMessage))
    {
        return Results.BadRequest(new { message = protectionMessage });
    }

    await contactEmailService.SendContactEmailAsync(new ContactFormSubmission(request.Name, request.Email, request.Subject, request.Message), httpContext.RequestAborted);
    return Results.Ok(new { message = "Dankie! Jou boodskap is gestuur." });
}).RequireRateLimiting("contact-submit").DisableAntiforgery();

app.MapGet("/robots.txt", () =>
{
    var sitemapUrl = publicSite.PublicUrl("/sitemap.xml");
    var robots = $$"""
                   User-agent: *
                   Allow: /

                   Sitemap: {{sitemapUrl}}
                   """;

    return Results.Text(robots, "text/plain; charset=utf-8");
});

app.MapGet("/sitemap.xml", async (HttpContext httpContext, IStoryCatalogService storyCatalogService,
    IBlogCatalogService blogCatalog, IStoreProductCatalogService productCatalog) =>
{
    var paths = new List<string>
    {
        "/",
        "/luister",
        "/resources",
        "/opsies",
        "/meer-oor-ons",
        "/blog",
        "/gratis",
        "/karakters",
        "/winkel"
    };

    var freeStoriesTask = storyCatalogService.GetFreeStoriesAsync(httpContext.RequestAborted);
    var luisterStoriesTask = storyCatalogService.GetLuisterStoriesAsync(httpContext.RequestAborted);
    var luisterPlaylistsTask = storyCatalogService.GetLuisterPlaylistsAsync(cancellationToken: httpContext.RequestAborted);
    var postsTask = blogCatalog.GetPublishedPostsAsync(httpContext.RequestAborted);
    var productsTask = productCatalog.GetEnabledProductsAsync(httpContext.RequestAborted);
    await Task.WhenAll(freeStoriesTask, luisterStoriesTask, luisterPlaylistsTask, postsTask, productsTask);

    paths.AddRange(postsTask.Result.Select(post => $"/blog/{Uri.EscapeDataString(post.Slug)}"));
    paths.AddRange(productsTask.Result.Where(product => product.IsEnabled)
        .Select(product => $"/winkel/produk/{Uri.EscapeDataString(product.Slug)}"));

    paths.AddRange(freeStoriesTask.Result.Select(story => $"/luister/{Uri.EscapeDataString(story.Slug)}"));
    paths.AddRange(luisterStoriesTask.Result.Select(story => $"/luister/{Uri.EscapeDataString(story.Slug)}"));
    paths.AddRange(luisterPlaylistsTask.Result.Select(playlist => $"/luister/speellys/{Uri.EscapeDataString(playlist.Slug)}"));
    paths.AddRange(luisterPlaylistsTask.Result.Select(playlist => $"/luister/speellys/{Uri.EscapeDataString(playlist.Slug)}/stories"));
    paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var document = new XDocument(
        new XElement(ns + "urlset",
            paths.Select(path => new XElement(ns + "url",
                new XElement(ns + "loc", publicSite.PublicUrl(path))))));

    return Results.Content(document.ToString(SaveOptions.DisableFormatting), "application/xml; charset=utf-8");
});

var legacyFreeStorySlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
using (var scope = app.Services.CreateScope())
{
    var storyCatalogService = scope.ServiceProvider.GetRequiredService<IStoryCatalogService>();
    var freeStories = await storyCatalogService.GetFreeStoriesAsync();
    foreach (var story in freeStories)
    {
        if (!CanMapLegacyStorySlug(story.Slug))
        {
            continue;
        }

        legacyFreeStorySlugs.Add(story.Slug);
    }
}

foreach (var slug in legacyFreeStorySlugs)
{
    app.MapGet($"/{slug}", () => Results.Redirect($"/luister/{slug}", permanent: false));
}

if (args.Any(argument => string.Equals(argument, "--backfill-resource-previews", StringComparison.OrdinalIgnoreCase)))
{
    using var scope = app.Services.CreateScope();
    var backfillService = scope.ServiceProvider.GetRequiredService<IResourceDocumentPreviewBackfillService>();
    var result = await backfillService.BackfillMissingPreviewsAsync();

    app.Logger.LogInformation(
        "Resource preview backfill finished. scanned={ScannedCount} created={CreatedCount} errors={ErrorCount}",
        result.ScannedCount,
        result.CreatedCount,
        result.Errors.Count);

    foreach (var error in result.Errors.Take(25))
    {
        app.Logger.LogWarning("Resource preview backfill issue: {Error}", error);
    }

    if (result.Errors.Count > 25)
    {
        app.Logger.LogWarning(
            "Resource preview backfill omitted {RemainingCount} additional errors from the log output.",
            result.Errors.Count - 25);
    }

    Environment.ExitCode = result.Errors.Count == 0 ? 0 : 1;
    return;
}

if (args.Any(argument => string.Equals(argument, "--sync-wordpress-users", StringComparison.OrdinalIgnoreCase)))
{
    using var scope = app.Services.CreateScope();
    var migrationService = scope.ServiceProvider.GetRequiredService<IWordPressMigrationService>();
    var result = await migrationService.SyncAsync();

    app.Logger.LogInformation(
        "WordPress sync finished. users={ImportedUsers} subscribers={UpsertedSubscribers} avatars={UploadedAvatars} periods={UpsertedMembershipPeriods} orders={UpsertedMembershipOrders} subscriptions={UpsertedSubscriptions} discount_codes={ImportedDiscountCodes} discount_code_tiers={ImportedDiscountCodeTiers} discount_code_redemptions={ImportedDiscountCodeRedemptions} active={UpsertedCurrentEntitlements} cancelled={CancelledCurrentEntitlements} auth_backfill={BackfilledAuthSubscribers} errors={ErrorCount}",
        result.ImportedUsers,
        result.UpsertedSubscribers,
        result.UploadedAvatars,
        result.UpsertedMembershipPeriods,
        result.UpsertedMembershipOrders,
        result.UpsertedSubscriptions,
        result.ImportedDiscountCodes,
        result.ImportedDiscountCodeTiers,
        result.ImportedDiscountCodeRedemptions,
        result.UpsertedCurrentEntitlements,
        result.CancelledCurrentEntitlements,
        result.BackfilledAuthSubscribers,
        result.Errors.Count);

    foreach (var error in result.Errors.Take(25))
    {
        app.Logger.LogWarning("WordPress sync issue: {Error}", error);
    }

    if (result.Errors.Count > 25)
    {
        app.Logger.LogWarning(
            "WordPress sync omitted {RemainingCount} additional errors from the log output.",
            result.Errors.Count - 25);
    }

    Environment.ExitCode = result.Errors.Count == 0 ? 0 : 1;
    return;
}

if (args.Any(argument => string.Equals(argument, "--retry-overdue-paystack", StringComparison.OrdinalIgnoreCase)))
{
    using var scope = app.Services.CreateScope();
    var retryService = scope.ServiceProvider.GetRequiredService<PaystackAuthorizationRetryBatchService>();
    const string ExcludeSubscriberArgumentPrefix = "--retry-overdue-paystack-exclude-subscriber=";
    var excludedSubscriberIds = args
        .Where(argument => argument.StartsWith(ExcludeSubscriberArgumentPrefix, StringComparison.OrdinalIgnoreCase))
        .Select(argument => argument[ExcludeSubscriberArgumentPrefix.Length..].Trim())
        .Where(argument => !string.IsNullOrWhiteSpace(argument))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    var result = await retryService.RetryEligibleSubscriptionsAsync(excludedSubscriberIds: excludedSubscriberIds);

    app.Logger.LogInformation(
        "Paystack overdue retry batch finished. problematic={ProblematicCount} retry_ready={RetryReadyCount} attempted={AttemptedCount} succeeded={SucceededCount} failed={FailedCount} skipped_recent={SkippedRecentCount} skipped_missing_token={SkippedMissingTokenCount} skipped_not_actionable={SkippedNotActionableCount} skipped_missing_data={SkippedMissingDataCount} skipped_missing_billing_amount={SkippedMissingBillingAmountCount} skipped_duplicate_current_subscription={SkippedDuplicateCurrentSubscriptionCount} excluded_subscribers={ExcludedSubscriberCount} errors={ErrorCount}",
        result.TotalProblematicChargeKeys,
        result.RetryReadyCandidates,
        result.AttemptedCount,
        result.SucceededCount,
        result.FailedCount,
        result.SkippedRecentRetryCount,
        result.SkippedMissingTokenCount,
        result.SkippedNotActionableLiveCount,
        result.SkippedMissingEmailOrPlanCount,
        result.SkippedMissingBillingAmountCount,
        result.SkippedDuplicateCurrentSubscriptionCount,
        excludedSubscriberIds.Count,
        result.Errors.Count);

    foreach (var attempt in result.Attempts.Take(50))
    {
        app.Logger.LogInformation(
            "Paystack retry batch item. email={Email} subscription_id={SubscriptionId} charge_key={ChargeKey} status={AttemptStatus} reference={Reference} next_payment={NextPaymentDate} message={Message}",
            attempt.Email,
            attempt.SubscriptionId,
            attempt.ChargeKey,
            attempt.AttemptStatus,
            attempt.Reference,
            attempt.NextPaymentDateUtc,
            attempt.Message);
    }

    foreach (var error in result.Errors.Take(25))
    {
        app.Logger.LogWarning("Paystack retry batch issue: {Error}", error);
    }

    Environment.ExitCode = result.Errors.Count == 0 ? 0 : 1;
    return;
}

app.MapProfileAvatarEndpoints();
app.MapStaticAssets().WithMetadata(new PublishedStaticAsset());
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static async Task<bool> TryServeBundledBlazorRuntimeScriptAsync(HttpContext httpContext)
{
    var fileName = httpContext.Request.Path.Value switch
    {
        "/_framework/bit.blazor.web.es2019.js" => "bit.blazor.web.es2019.js",
        "/_framework/bit.blazor.server.es2019.js" => "bit.blazor.server.es2019.js",
        _ => null
    };

    if (string.IsNullOrWhiteSpace(fileName))
    {
        return false;
    }

    var physicalPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "_framework", fileName);
    if (!File.Exists(physicalPath))
    {
        return false;
    }

    httpContext.Response.ContentType = "text/javascript; charset=utf-8";
    await httpContext.Response.SendFileAsync(physicalPath, httpContext.RequestAborted);
    return true;
}

static string BuildContentSecurityPolicy(
    HttpRequest request,
    bool isDevelopment,
    string? postHogHostUrl,
    string? cspNonce,
    CloudflareR2Options cloudflareR2Options)
{
    var postHogHostOrigin = TryGetCspHostOrigin(postHogHostUrl);
    var postHogAssetsOrigin = TryGetPostHogAssetsOrigin(postHogHostOrigin);
    var scriptSources = BuildScriptSources(postHogHostOrigin, postHogAssetsOrigin, cspNonce, includeUnsafeInlineCompatibility: true);
    var scriptElementSources = BuildScriptSources(postHogHostOrigin, postHogAssetsOrigin, cspNonce, includeUnsafeInlineCompatibility: false);
    var formActionSources = BuildFormActionSources(request, isDevelopment);
    var frameSources = BuildFrameSources();
    var mediaSources = BuildMediaSources(cloudflareR2Options);
    var connectSources = isDevelopment
        ? "'self' https: http://localhost:* http://127.0.0.1:* ws://localhost:* ws://127.0.0.1:* wss:"
        : "'self' https: wss:";

    return $"default-src 'self'; base-uri 'self'; form-action {formActionSources}; object-src 'none'; frame-ancestors 'self'; frame-src {frameSources}; img-src 'self' data: https:; media-src {mediaSources}; font-src 'self' data:; connect-src {connectSources}; manifest-src 'self'; script-src {scriptSources}; script-src-elem {scriptElementSources}; script-src-attr 'unsafe-inline'; style-src 'self' 'unsafe-inline'; style-src-elem 'self'; style-src-attr 'unsafe-inline';";
}

static string BuildMediaSources(CloudflareR2Options cloudflareR2Options)
{
    var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "'self'",
        "blob:",
        "https://*.cloudflarestream.com",
        "https://iframe.videodelivery.net",
        "https://videodelivery.net"
    };

    var accountId = cloudflareR2Options.AccountId.Trim();
    if (Regex.IsMatch(accountId, "^[a-z0-9]+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
    {
        sources.Add($"https://{accountId}.r2.cloudflarestorage.com");
    }

    var publicBaseOrigin = TryGetCspHostOrigin(cloudflareR2Options.PublicBaseUrl);
    if (!string.IsNullOrWhiteSpace(publicBaseOrigin))
    {
        sources.Add(publicBaseOrigin);
    }

    return string.Join(' ', sources);
}

static string BuildFormActionSources(HttpRequest request, bool isDevelopment)
{
    var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "'self'",
        "https://sandbox.payfast.co.za",
        "https://www.payfast.co.za",
        "https://checkout.paystack.com"
    };

    if (isDevelopment)
    {
        AddDevelopmentFormActionOrigins(sources, request);
    }

    return string.Join(' ', sources);
}

static void AddDevelopmentFormActionOrigins(HashSet<string> sources, HttpRequest request)
{
    var requestOrigin = TryGetRequestOrigin(request);
    if (!string.IsNullOrWhiteSpace(requestOrigin))
    {
        sources.Add(requestOrigin);
    }

    var port = request.Host.Port;
    if (!port.HasValue)
    {
        return;
    }

    foreach (var scheme in new[] { Uri.UriSchemeHttp, Uri.UriSchemeHttps })
    {
        sources.Add($"{scheme}://localhost:{port.Value}");
        sources.Add($"{scheme}://127.0.0.1:{port.Value}");
    }
}

static string? TryGetRequestOrigin(HttpRequest request)
{
    if (!request.Host.HasValue)
    {
        return null;
    }

    try
    {
        var builder = new UriBuilder(request.Scheme, request.Host.Host);
        builder.Port = request.Host.Port ?? -1;
        return builder.Uri.GetLeftPart(UriPartial.Authority);
    }
    catch (UriFormatException)
    {
        return null;
    }
}

static string? TryGetCspHostOrigin(string? url)
{
    if (string.IsNullOrWhiteSpace(url))
    {
        return null;
    }

    if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
    {
        return null;
    }

    return uri.IsDefaultPort ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port}";
}

static string BuildScriptSources(string? postHogHostOrigin, string? postHogAssetsOrigin, string? cspNonce, bool includeUnsafeInlineCompatibility)
{
    var sources = new List<string>
    {
        "'self'",
        "https://static.cloudflareinsights.com"
    };

    if (!string.IsNullOrWhiteSpace(postHogHostOrigin))
    {
        sources.Add(postHogHostOrigin);
    }

    if (!string.IsNullOrWhiteSpace(postHogAssetsOrigin) &&
        !string.Equals(postHogAssetsOrigin, postHogHostOrigin, StringComparison.OrdinalIgnoreCase))
    {
        sources.Add(postHogAssetsOrigin);
    }

    if (!string.IsNullOrWhiteSpace(cspNonce))
    {
        sources.Add($"'nonce-{cspNonce}'");
    }

    if (includeUnsafeInlineCompatibility)
    {
        // Keep existing inline handler attributes working while inline script blocks stay nonce-gated.
        sources.Add("'unsafe-inline'");
    }

    return string.Join(' ', sources);
}

static string BuildFrameSources()
{
    var sources = new[]
    {
        "'self'",
        "https://www.youtube-nocookie.com",
        "https://www.youtube.com",
        "https://iframe.videodelivery.net",
        "https://*.cloudflarestream.com"
    };

    return string.Join(' ', sources);
}

static string? TryGetPostHogAssetsOrigin(string? postHogHostOrigin)
{
    if (string.IsNullOrWhiteSpace(postHogHostOrigin) ||
        !Uri.TryCreate(postHogHostOrigin, UriKind.Absolute, out var uri))
    {
        return null;
    }

    const string postHogHostSuffix = ".i.posthog.com";
    if (!uri.Host.EndsWith(postHogHostSuffix, StringComparison.OrdinalIgnoreCase))
    {
        return null;
    }

    var hostPrefix = uri.Host[..^postHogHostSuffix.Length];
    if (string.IsNullOrWhiteSpace(hostPrefix))
    {
        return null;
    }

    if (hostPrefix.EndsWith("-assets", StringComparison.OrdinalIgnoreCase))
    {
        return postHogHostOrigin;
    }

    var assetsHost = $"{hostPrefix}-assets{postHogHostSuffix}";
    return uri.IsDefaultPort ? $"{uri.Scheme}://{assetsHost}" : $"{uri.Scheme}://{assetsHost}:{uri.Port}";
}

static bool IsLikelySameSiteRequest(HttpContext httpContext)
{
    var secFetchSite = httpContext.Request.Headers["Sec-Fetch-Site"].ToString();
    if (!string.IsNullOrWhiteSpace(secFetchSite) &&
        !string.Equals(secFetchSite, "same-origin", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(secFetchSite, "same-site", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(secFetchSite, "none", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var refererValue = httpContext.Request.Headers.Referer.ToString();
    if (string.IsNullOrWhiteSpace(refererValue))
    {
        return true;
    }

    if (!Uri.TryCreate(refererValue, UriKind.Absolute, out var refererUri))
    {
        return false;
    }

    return string.Equals(refererUri.Host, httpContext.Request.Host.Host, StringComparison.OrdinalIgnoreCase);
}

static bool IsPublicAssetRequest(HttpContext context)
{
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        return false;

    var endpoint = context.GetEndpoint();
    var path = context.Request.Path;
    if (endpoint?.Metadata.GetMetadata<PublishedStaticAsset>() is not null)
    {
        return IsImagePath(path.Value) || Path.GetExtension(path.Value)?.ToLowerInvariant() is
            ".css" or ".js" or ".mjs" or ".woff" or ".woff2" or ".ttf" or ".otf";
    }

    // Uploaded branding images can be served by StaticFileMiddleware outside the manifest.
    return endpoint is null && path.StartsWithSegments("/branding") && IsImagePath(path.Value);
}

static bool IsWebsiteBrowserRequest(HttpContext context) =>
    !context.Request.Path.StartsWithSegments("/api/mobile") &&
    (context.Request.Headers.ContainsKey("Sec-Fetch-Mode") ||
     context.Request.Headers.UserAgent.ToString().StartsWith("Mozilla/", StringComparison.OrdinalIgnoreCase));

static bool IsMobileAppRequest(HttpContext httpContext) =>
    string.Equals(
        httpContext.Request.Headers[MobileAppHeaderName].ToString(),
        MobileAppHeaderValue,
        StringComparison.Ordinal);

static bool TryResolveMobileAssociationFile(PathString path, out string fileName, out string contentType)
{
    if (path.Equals("/.well-known/assetlinks.json", StringComparison.OrdinalIgnoreCase))
    {
        fileName = "assetlinks.json";
        contentType = "application/json; charset=utf-8";
        return true;
    }

    if (path.Equals("/.well-known/apple-app-site-association", StringComparison.OrdinalIgnoreCase))
    {
        fileName = "apple-app-site-association";
        contentType = "application/json; charset=utf-8";
        return true;
    }

    fileName = string.Empty;
    contentType = string.Empty;
    return false;
}

static bool IsLikelySameSiteMediaRequest(HttpContext httpContext)
{
    var secFetchSite = httpContext.Request.Headers["Sec-Fetch-Site"].ToString();
    if (!string.IsNullOrWhiteSpace(secFetchSite))
    {
        return string.Equals(secFetchSite, "same-origin", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(secFetchSite, "same-site", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(secFetchSite, "none", StringComparison.OrdinalIgnoreCase);
    }

    var originValue = httpContext.Request.Headers.Origin.ToString();
    if (string.IsNullOrWhiteSpace(originValue))
    {
        return true;
    }

    if (!Uri.TryCreate(originValue, UriKind.Absolute, out var originUri))
    {
        return false;
    }

    return string.Equals(originUri.Host, httpContext.Request.Host.Host, StringComparison.OrdinalIgnoreCase);
}

static bool IsBlockedPublicAudioPath(PathString path)
{
    var value = path.Value;
    if (string.IsNullOrWhiteSpace(value))
    {
        return false;
    }

    if (!value.StartsWith("/stories/", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var extension = Path.GetExtension(value);
    return string.Equals(extension, ".mpeg", StringComparison.OrdinalIgnoreCase)
        || string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
        || string.Equals(extension, ".m4a", StringComparison.OrdinalIgnoreCase)
        || string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase)
        || string.Equals(extension, ".ogg", StringComparison.OrdinalIgnoreCase);
}

static void ApplyAudioResponseSecurityHeaders(HttpContext httpContext)
{
    httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    httpContext.Response.Headers.Expires = "0";
    httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
    httpContext.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    httpContext.Response.Headers["Content-Disposition"] = "inline";
}

static void ApplyVideoResponseSecurityHeaders(HttpContext httpContext) =>
    ApplyAudioResponseSecurityHeaders(httpContext);

static bool IsAllowedImageProxySource(Uri sourceUri)
{
    if (!string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(sourceUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    return string.Equals(sourceUri.Host, "media.prioritybit.co.za", StringComparison.OrdinalIgnoreCase);
}

static async Task<IResult> ProxyImageFromOriginAsync(
    HttpContext httpContext,
    IHttpClientFactory httpClientFactory,
    Uri sourceUri)
{
    try
    {
        using var upstreamRequest = new HttpRequestMessage(HttpMethod.Get, sourceUri);
        upstreamRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        ForwardConditionalImageHeader(httpContext, upstreamRequest, "If-None-Match");
        ForwardConditionalImageHeader(httpContext, upstreamRequest, "If-Modified-Since");

        using var upstreamResponse = await httpClientFactory.CreateClient("audio-origin")
            .SendAsync(upstreamRequest, HttpCompletionOption.ResponseHeadersRead, httpContext.RequestAborted);

        if (upstreamResponse.StatusCode == HttpStatusCode.NotModified)
        {
            httpContext.Response.StatusCode = StatusCodes.Status304NotModified;
            ApplyImageProxyCacheHeaders(httpContext, upstreamResponse);
            return Results.Empty;
        }

        if (upstreamResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return Results.NotFound();
        }

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }

        httpContext.Response.StatusCode = (int)upstreamResponse.StatusCode;
        if (upstreamResponse.Content.Headers.ContentLength.HasValue)
        {
            httpContext.Response.ContentLength = upstreamResponse.Content.Headers.ContentLength.Value;
        }

        httpContext.Response.ContentType = upstreamResponse.Content.Headers.ContentType?.ToString()
            ?? ResolveImageMimeType(sourceUri.AbsolutePath);
        ApplyImageProxyCacheHeaders(httpContext, upstreamResponse);
        httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
        httpContext.Response.Headers["Cross-Origin-Resource-Policy"] = "same-site";

        await using var upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(httpContext.RequestAborted);
        await upstreamStream.CopyToAsync(httpContext.Response.Body, httpContext.RequestAborted);
        return Results.Empty;
    }
    catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
    {
        return Results.Empty;
    }
    catch (IOException) when (httpContext.RequestAborted.IsCancellationRequested)
    {
        return Results.Empty;
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status502BadGateway);
    }
}

static void ForwardConditionalImageHeader(
    HttpContext httpContext,
    HttpRequestMessage upstreamRequest,
    string headerName)
{
    var headerValue = httpContext.Request.Headers[headerName].ToString();
    if (!string.IsNullOrWhiteSpace(headerValue))
    {
        upstreamRequest.Headers.TryAddWithoutValidation(headerName, headerValue);
    }
}

static void ApplyImageProxyCacheHeaders(HttpContext httpContext, HttpResponseMessage upstreamResponse)
{
    ApplyImageCacheHeaders(httpContext.Response);

    if (upstreamResponse.Headers.ETag is not null)
    {
        httpContext.Response.Headers.ETag = upstreamResponse.Headers.ETag.ToString();
    }

    if (upstreamResponse.Content.Headers.LastModified.HasValue)
    {
        httpContext.Response.Headers.LastModified = upstreamResponse.Content.Headers.LastModified.Value.ToString("R", CultureInfo.InvariantCulture);
    }
}

static void ApplyImageCacheHeaders(HttpResponse response)
{
    response.Headers.CacheControl = LongLivedImageCacheControl;
}

static bool IsLongLivedStaticAsset(PathString requestPath, string? contentType, string? fileName)
{
    var path = requestPath.Value ?? fileName ?? string.Empty;
    var extension = Path.GetExtension(path).ToLowerInvariant();
    if (extension is ".css" or ".js" or ".mjs" or ".woff" or ".woff2" or ".ttf" or ".otf" or ".map" or ".json" or ".webmanifest")
    {
        return true;
    }

    return !string.IsNullOrWhiteSpace(contentType) &&
        (contentType.StartsWith("font/", StringComparison.OrdinalIgnoreCase) ||
         contentType.Equals("text/css", StringComparison.OrdinalIgnoreCase) ||
         contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase));
}

static bool IsStaticImageResponse(string? contentType, string? fileName)
{
    if (!string.IsNullOrWhiteSpace(contentType) &&
        contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    return IsImagePath(fileName);
}

static bool IsImagePath(string? path)
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return false;
    }

    return Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".avif" or ".gif" or ".ico" or ".jpeg" or ".jpg" or ".png" or ".svg" or ".webp" => true,
        _ => false
    };
}

static bool TryResolveStoryPathTarget(PathString path, out string source, out string slug)
{
    source = string.Empty;
    slug = string.Empty;
    var value = path.Value;
    return StoryAccessPolicy.TryParseStoryPath(value, out source, out slug);
}

static async Task<bool> HasRequiredStoryAccessAsync(
    ISubscriptionLedgerService subscriptionLedgerService,
    string? email,
    StoryAccessRequirement requirement,
    CancellationToken cancellationToken = default)
{
    if (requirement == StoryAccessRequirement.Free)
    {
        return !string.IsNullOrWhiteSpace(email);
    }

    if (!StoryAccessPolicy.RequiresPaidSubscription(requirement))
    {
        return true;
    }

    if (string.IsNullOrWhiteSpace(email))
    {
        return false;
    }

    var tierCodes = StoryAccessPolicy.GetAllowedTierCodes(requirement);
    if (tierCodes.Count == 0)
    {
        return false;
    }

    var checks = tierCodes
        .Select(tierCode => subscriptionLedgerService.HasActiveSubscriptionForTierAsync(email, tierCode, cancellationToken))
        .ToArray();

    var results = await Task.WhenAll(checks);
    return results.Any(result => result);
}

static string? GetSafeStoryReturnUrl(string? returnUrl)
{
    var normalized = NormalizeReturnPathCandidate(returnUrl);
    if (string.IsNullOrWhiteSpace(normalized))
    {
        return null;
    }

    if (!normalized.StartsWith("/", StringComparison.Ordinal) ||
        normalized.StartsWith("//", StringComparison.Ordinal))
    {
        return null;
    }

    return StoryAccessPolicy.TryParseStoryPath(normalized, out _, out _)
        ? normalized
        : null;
}

static string? GetSafeCheckoutReturnUrl(string? returnUrl, PaymentPlan plan)
{
    var afterPicker = ProfileAvatarCatalog.OnboardingReturnPath(returnUrl);
    var destination = afterPicker ?? returnUrl;
    var safePath = GetSafeStoryReturnUrl(destination);
    if (plan.IsSchoolPlan && string.Equals(NormalizeReturnPathCandidate(destination), "/skool-admin", StringComparison.OrdinalIgnoreCase))
    {
        safePath = "/skool-admin";
    }

    return afterPicker is null ? safePath : ProfileAvatarCatalog.SelectionPath(safePath);
}

static string? NormalizeReturnPathCandidate(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var candidate = value.Trim();
    for (var index = 0; index < 2; index++)
    {
        if (candidate.StartsWith("/", StringComparison.Ordinal))
        {
            break;
        }

        if (!candidate.Contains('%', StringComparison.Ordinal))
        {
            break;
        }

        try
        {
            candidate = Uri.UnescapeDataString(candidate);
        }
        catch
        {
            break;
        }
    }

    return candidate;
}

static bool IsGratisPath(PathString path)
{
    var value = path.Value;
    if (string.IsNullOrWhiteSpace(value))
    {
        return false;
    }

    return string.Equals(value, "/gratis", StringComparison.OrdinalIgnoreCase) ||
           value.StartsWith("/gratis/", StringComparison.OrdinalIgnoreCase);
}

static bool IsAdminManagementPath(PathString path)
{
    var value = path.Value;
    if (string.IsNullOrWhiteSpace(value))
    {
        return false;
    }

    return string.Equals(value, "/admin", StringComparison.OrdinalIgnoreCase) ||
           value.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(value, "/api/admin", StringComparison.OrdinalIgnoreCase) ||
           value.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase);
}

static string ResolveGratisRedirectPath(PathString path, QueryString queryString)
{
    var value = path.Value;
    if (string.IsNullOrWhiteSpace(value))
    {
        return "/luister";
    }

    var mappedPath = string.Equals(value, "/gratis", StringComparison.OrdinalIgnoreCase)
        ? "/luister"
        : value.StartsWith("/gratis/", StringComparison.OrdinalIgnoreCase)
            ? $"/luister/{value["/gratis/".Length..]}"
            : "/luister";

    var query = queryString.HasValue ? queryString.Value : string.Empty;
    return $"{mappedPath}{query}";
}

static bool HasHomeOverrideQuery(IQueryCollection query)
{
    if (!query.TryGetValue("home", out var value))
    {
        return false;
    }

    var token = value.ToString();
    return string.Equals(token, "1", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(token, "true", StringComparison.OrdinalIgnoreCase);
}

static bool TryNormalizeStorySlug(string? slug, out string normalizedSlug)
{
    normalizedSlug = string.Empty;
    if (string.IsNullOrWhiteSpace(slug))
    {
        return false;
    }

    var candidate = slug.Trim().ToLowerInvariant();
    if (candidate.Length is < 3 or > 180)
    {
        return false;
    }

    if (candidate[0] == '-' || candidate[^1] == '-')
    {
        return false;
    }

    var previousWasDash = false;
    foreach (var character in candidate)
    {
        if (character == '-')
        {
            if (previousWasDash)
            {
                return false;
            }

            previousWasDash = true;
            continue;
        }

        previousWasDash = false;
        if (!char.IsAsciiLetterOrDigit(character) || char.IsUpper(character))
        {
            return false;
        }
    }

    normalizedSlug = candidate;
    return true;
}

static string NormalizeStoryTrackingSource(string? source, string? storyPath)
{
    if (!string.IsNullOrWhiteSpace(source))
    {
        var normalizedSource = source.Trim().ToLowerInvariant();
        if (normalizedSource is "gratis" or "luister")
        {
            return normalizedSource;
        }
    }

    var normalizedPath = ResolveOptionalTrackingPath(storyPath);
    if (normalizedPath is not null)
    {
        if (normalizedPath.StartsWith("/gratis/", StringComparison.OrdinalIgnoreCase))
        {
            return "gratis";
        }

        if (normalizedPath.StartsWith("/luister/", StringComparison.OrdinalIgnoreCase))
        {
            return "luister";
        }
    }

    return "unknown";
}

static string ResolveStoryTrackingPath(string? storyPath, string storySlug, string source)
{
    var normalizedPath = ResolveOptionalTrackingPath(storyPath);
    if (normalizedPath is not null)
    {
        return normalizedPath;
    }

    return source switch
    {
        "gratis" => $"/luister/{Uri.EscapeDataString(storySlug)}",
        "luister" => $"/luister/{Uri.EscapeDataString(storySlug)}",
        _ => $"/luister/{Uri.EscapeDataString(storySlug)}"
    };
}

static string? ResolveOptionalTrackingPath(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var candidate = value.Trim();
    if (!candidate.StartsWith("/", StringComparison.Ordinal) ||
        candidate.StartsWith("//", StringComparison.Ordinal))
    {
        return null;
    }

    if (candidate.Length > 256)
    {
        candidate = candidate[..256];
    }

    return candidate;
}

static string? NormalizeOortjiesClickSide(string? side)
{
    if (string.IsNullOrWhiteSpace(side))
    {
        return null;
    }

    var normalizedSide = side.Trim().ToLowerInvariant();
    return normalizedSide is "top" or "right" or "bottom" or "left"
        ? normalizedSide
        : null;
}

static decimal NormalizeListenSeconds(decimal? listenedSeconds)
{
    var value = listenedSeconds ?? 0m;
    if (value <= 0m)
    {
        return 0m;
    }

    return decimal.Round(Math.Clamp(value, 0m, 3600m), 3, MidpointRounding.AwayFromZero);
}

static decimal? NormalizeOptionalSeconds(decimal? value)
{
    if (value is null || value <= 0m)
    {
        return null;
    }

    return decimal.Round(Math.Clamp(value.Value, 0m, 43200m), 3, MidpointRounding.AwayFromZero);
}

static decimal? NormalizeOptionalDuration(decimal? value)
{
    if (value is null || value <= 0m)
    {
        return null;
    }

    return decimal.Round(Math.Clamp(value.Value, 0m, 43200m), 3, MidpointRounding.AwayFromZero);
}

static string NormalizeStoryListenEventType(string? eventType)
{
    if (string.IsNullOrWhiteSpace(eventType))
    {
        return "progress";
    }

    return eventType.Trim().ToLowerInvariant() switch
    {
        "progress" => "progress",
        "pause" => "pause",
        "ended" => "ended",
        "pagehide" => "pagehide",
        "visibilityhidden" => "visibilityhidden",
        _ => "progress"
    };
}

static bool TryResolvePaymentProvider(string? provider, out string resolvedProvider)
{
    if (string.IsNullOrWhiteSpace(provider))
    {
        resolvedProvider = "paystack";
        return true;
    }

    if (string.Equals(provider, "paystack", StringComparison.OrdinalIgnoreCase))
    {
        resolvedProvider = "paystack";
        return true;
    }

    if (string.Equals(provider, "payfast", StringComparison.OrdinalIgnoreCase))
    {
        resolvedProvider = "payfast";
        return true;
    }

    resolvedProvider = string.Empty;
    return false;
}

static bool TryBuildStoreCheckoutDraft(
    IFormCollection form,
    IReadOnlyList<StoreProduct> availableProducts,
    out StoreOrderDraft? draft,
    out int amountInCents,
    out string? errorMessage,
    out string validationIssue)
{
    draft = null;
    amountInCents = 0;
    errorMessage = null;
    validationIssue = string.Empty;

    if (availableProducts.Count == 0)
    {
        validationIssue = "products_unavailable";
        errorMessage = "Die winkel is tans leeg. Probeer asseblief later weer.";
        return false;
    }

    if (StoreCheckoutRules.HasUnavailableProducts(form, availableProducts))
    {
        validationIssue = "products_unavailable";
        errorMessage = "'n Produk in jou mandjie is nie meer beskikbaar nie. Gaan jou mandjie na en probeer weer.";
        return false;
    }

    if (form["terme"] != "aanvaar")
    {
        validationIssue = "terms";
        errorMessage = "Aanvaar asseblief die terme en voorwaardes voordat jy betaal.";
        return false;
    }

    var items = new List<StoreOrderItemDraft>();
    var deliveryFeeWaived = false;
    foreach (var product in availableProducts.Where(product => product.IsEnabled))
    {
        var fieldName = $"qty-{product.Slug}";
        var rawQuantity = form[fieldName].ToString();
        if (string.IsNullOrWhiteSpace(rawQuantity))
        {
            continue;
        }

        if (!int.TryParse(rawQuantity, NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity) ||
            quantity is < 0 or > 10)
        {
            validationIssue = "quantity";
            errorMessage = $"Gebruik asseblief 'n geldige hoeveelheid vir {product.Name}.";
            return false;
        }

        if (quantity == 0)
        {
            continue;
        }

        items.Add(new StoreOrderItemDraft(
            ProductSlug: product.Slug,
            ProductName: product.Name,
            Quantity: quantity,
            UnitPriceZar: product.UnitPriceZar));
        deliveryFeeWaived |= product.WaivesDeliveryFee;
    }

    if (items.Count == 0)
    {
        validationIssue = "empty_cart";
        errorMessage = "Kies asseblief ten minste een StorieTjommie.";
        return false;
    }

    var totalQuantity = items.Sum(item => item.Quantity);
    if (totalQuantity > 20)
    {
        validationIssue = "quantity";
        errorMessage = "Jy kan tans tot 20 teddies in een bestelling plaas.";
        return false;
    }

    var customerName = NormalizeOptionalFormText(form["naam"], 120);
    if (string.IsNullOrWhiteSpace(customerName))
    {
        validationIssue = "name";
        errorMessage = "Vul asseblief jou naam in.";
        return false;
    }

    var customerEmail = NormalizeOptionalFormText(form["epos"], 254)?.ToLowerInvariant();
    if (string.IsNullOrWhiteSpace(customerEmail) || !IsValidEmail(customerEmail))
    {
        validationIssue = "email";
        errorMessage = "Gebruik asseblief 'n geldige e-posadres.";
        return false;
    }

    var customerPhone = NormalizeOptionalFormText(form["selfoon"], 40);
    if (string.IsNullOrWhiteSpace(customerPhone) || !IsValidMobileNumber(customerPhone))
    {
        validationIssue = "phone";
        errorMessage = "Gebruik asseblief 'n geldige selfoonnommer.";
        return false;
    }

    var deliveryAddressLine1 = NormalizeOptionalFormText(form["adresLyn1"], 250);
    if (string.IsNullOrWhiteSpace(deliveryAddressLine1))
    {
        validationIssue = "address";
        errorMessage = "Vul asseblief jou straatadres in.";
        return false;
    }

    var deliveryCity = NormalizeOptionalFormText(form["stad"], 120);
    if (string.IsNullOrWhiteSpace(deliveryCity))
    {
        validationIssue = "city";
        errorMessage = "Vul asseblief jou stad of dorp in.";
        return false;
    }

    var deliveryPostalCode = NormalizeOptionalFormText(form["poskode"], 20);
    if (string.IsNullOrWhiteSpace(deliveryPostalCode) ||
        deliveryPostalCode.Length < 3 ||
        !Regex.IsMatch(deliveryPostalCode, @"^[A-Za-z0-9 -]{3,20}$", RegexOptions.CultureInvariant))
    {
        validationIssue = "postal_code";
        errorMessage = "Gebruik asseblief 'n geldige poskode.";
        return false;
    }

    var checkoutItems = AddStoreDeliveryLineItem(items, deliveryFeeWaived);
    var summarySlug = items.Count == 1 ? items[0].ProductSlug : "multi-item-order";
    var summaryName = items.Count == 1 ? items[0].ProductName : "Gemengde StorieTjommie bestelling";
    var summaryUnitPriceZar = items.Count == 1 ? items[0].UnitPriceZar : 0m;
    var orderReference = BuildStoreOrderReference(summarySlug);
    var totalPriceZar = checkoutItems.Sum(item => item.LineTotalZar);
    if (!StoreCheckoutRules.MatchesDisplayedTotal(form["cartTotalCents"], totalPriceZar))
    {
        validationIssue = "total_changed";
        errorMessage = "Die prys of aflewering van jou bestelling het verander. Gaan die nuwe totaal in jou mandjie na en probeer weer.";
        return false;
    }
    amountInCents = decimal.ToInt32(decimal.Round(totalPriceZar * 100m, 0, MidpointRounding.AwayFromZero));
    draft = new StoreOrderDraft(
        OrderReference: orderReference,
        ProductSlug: summarySlug,
        ProductName: summaryName,
        Quantity: totalQuantity,
        UnitPriceZar: summaryUnitPriceZar,
        Items: checkoutItems,
        DeliveryFeeWaived: deliveryFeeWaived,
        CustomerName: customerName,
        CustomerEmail: customerEmail,
        CustomerPhone: customerPhone,
        DeliveryAddressLine1: deliveryAddressLine1,
        DeliveryAddressLine2: NormalizeOptionalFormText(form["adresLyn2"], 250),
        DeliverySuburb: NormalizeOptionalFormText(form["voorstad"], 120),
        DeliveryCity: deliveryCity,
        DeliveryPostalCode: deliveryPostalCode,
        Notes: NormalizeOptionalFormText(form["notas"], 2000));
    return true;
}

static IReadOnlyList<StoreOrderItemDraft> AddStoreDeliveryLineItem(
    IReadOnlyList<StoreOrderItemDraft> items,
    bool deliveryFeeWaived = false)
{
    if (deliveryFeeWaived ||
        items.Any(item => string.Equals(item.ProductSlug, StoreDeliveryProductSlug, StringComparison.OrdinalIgnoreCase)))
    {
        return items;
    }

    return
    [
        .. items,
        new StoreOrderItemDraft(
            ProductSlug: StoreDeliveryProductSlug,
            ProductName: StoreDeliveryProductName,
            Quantity: 1,
            UnitPriceZar: StoreDeliveryFeeZar)
    ];
}

static string? GetFirstSelectedStoreProductSlugFromForm(
    IFormCollection form,
    IReadOnlyList<StoreProduct> availableProducts)
{
    foreach (var product in availableProducts)
    {
        var rawQuantity = form[$"qty-{product.Slug}"].ToString();
        if (int.TryParse(rawQuantity, NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity) &&
            quantity > 0)
        {
            return product.Slug;
        }
    }

    return NormalizeOptionalFormText(form["produk"], 120);
}

static string BuildStoreItemSummary(IReadOnlyList<StoreOrderItemDraft> items) =>
    string.Join(
        ", ",
        items.Select(item => $"{item.ProductName} x{item.Quantity}"));

static string BuildStoreOrderReference(string productSlug)
{
    var now = DateTimeOffset.UtcNow;
    var uniqueSuffix = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..6].ToUpperInvariant();
    return $"W{now:yyMMddHHmmss}{uniqueSuffix}";
}

static async Task<IResult> HandlePaystackWebhookAsync(
    HttpContext httpContext,
    PaystackCheckoutService paystackCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoreOrderService storeOrderService,
    IStoreOrderNotificationService storeOrderNotificationService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger<Program> logger)
{
    using var reader = new StreamReader(httpContext.Request.Body, Encoding.UTF8);
    var payload = await reader.ReadToEndAsync(httpContext.RequestAborted);
    if (string.IsNullOrWhiteSpace(payload))
    {
        logger.LogWarning("Paystack webhook ignored: empty payload.");
        await subscriptionLedgerService.RecordPaystackWebhookFailureAsync(
            payload,
            failureStage: "request-empty",
            errorMessage: "Paystack webhook request body was empty.",
            httpContext.RequestAborted);
        return Results.BadRequest();
    }

    var signature = httpContext.Request.Headers["x-paystack-signature"].ToString();
    var signatureValid = paystackCheckoutService.IsWebhookSignatureValid(payload, signature);
    if (!signatureValid)
    {
        logger.LogWarning("Paystack webhook rejected: invalid signature.");
        await subscriptionLedgerService.RecordPaystackWebhookFailureAsync(
            payload,
            failureStage: "signature-validation",
            errorMessage: "Paystack webhook signature validation failed.",
            httpContext.RequestAborted);
        return Results.Unauthorized();
    }

    if (IsStorePaystackWebhookPayload(payload))
    {
        var storePersistResult = await storeOrderService.RecordPaystackWebhookAsync(payload, httpContext.RequestAborted);
        if (!storePersistResult.IsSuccess)
        {
            logger.LogWarning(
                "Paystack store persistence failed. Error={Error}",
                storePersistResult.ErrorMessage);
            await subscriptionLedgerService.RecordPaystackWebhookFailureAsync(
                payload,
                failureStage: "store-persist",
                errorMessage: storePersistResult.ErrorMessage ?? "Paystack store webhook could not be persisted.",
                httpContext.RequestAborted);

            return Results.Problem(
                title: "Paystack store webhook persistence failed",
                detail: storePersistResult.ErrorMessage,
                statusCode: StatusCodes.Status500InternalServerError);
        }
        else
        {
            await TryNotifyPaidStoreOrderAsync(
                storePersistResult,
                storeOrderNotificationService,
                logger,
                httpContext.RequestAborted);

            if (storePersistResult.Order is not null &&
                string.Equals(storePersistResult.Order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
            {
                await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
                    "store_order",
                    storePersistResult.Order.OrderReference,
                    "paid",
                    CancellationToken.None);
            }

            logger.LogInformation(
                "Paystack store order persisted. order_reference={Reference} payment_status={PaymentStatus}",
                storePersistResult.Order?.OrderReference,
                storePersistResult.Order?.PaymentStatus);
        }

        return Results.Ok();
    }

    var persistResult = await subscriptionLedgerService.RecordPaystackEventAsync(payload, httpContext.RequestAborted);
    if (!persistResult.IsSuccess)
    {
        logger.LogWarning(
            "Paystack subscription persistence failed. Error={Error}",
            persistResult.ErrorMessage);

        return Results.Problem(
            title: "Paystack subscription webhook persistence failed",
            detail: persistResult.ErrorMessage,
            statusCode: StatusCodes.Status500InternalServerError);
    }
    else
    {
        if (persistResult.IsDeferred || persistResult.IsCardVerification)
        {
            return Results.Ok();
        }

        string? subscriptionRecoveryReference = null;
        if (!string.IsNullOrWhiteSpace(payload))
        {
            try
            {
                using var payloadDocument = JsonDocument.Parse(payload);
                var payloadRoot = payloadDocument.RootElement;
                if (payloadRoot.ValueKind == JsonValueKind.Object &&
                    payloadRoot.TryGetProperty("event", out var eventElement) &&
                    eventElement.ValueKind == JsonValueKind.String &&
                    string.Equals(eventElement.GetString(), "charge.success", StringComparison.OrdinalIgnoreCase) &&
                    payloadRoot.TryGetProperty("data", out var dataElement) &&
                    dataElement.ValueKind == JsonValueKind.Object)
                {
                    if (dataElement.TryGetProperty("metadata", out var metadataElement) &&
                        metadataElement.ValueKind == JsonValueKind.Object)
                    {
                        if (metadataElement.TryGetProperty("subscription_key", out var subscriptionKeyElement) &&
                            subscriptionKeyElement.ValueKind == JsonValueKind.String)
                        {
                            subscriptionRecoveryReference = subscriptionKeyElement.GetString();
                        }

                        if (string.IsNullOrWhiteSpace(subscriptionRecoveryReference) &&
                            metadataElement.TryGetProperty("reference", out var metadataReferenceElement) &&
                            metadataReferenceElement.ValueKind == JsonValueKind.String)
                        {
                            subscriptionRecoveryReference = metadataReferenceElement.GetString();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(subscriptionRecoveryReference) &&
                        dataElement.TryGetProperty("reference", out var dataReferenceElement) &&
                        dataReferenceElement.ValueKind == JsonValueKind.String)
                    {
                        subscriptionRecoveryReference = dataReferenceElement.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                subscriptionRecoveryReference = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(subscriptionRecoveryReference))
        {
            await paystackCheckoutService.MarkCheckoutSessionStatusAsync(
                subscriptionRecoveryReference,
                "paid",
                httpContext.RequestAborted);
            await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
                "subscription",
                subscriptionRecoveryReference,
                "paid",
                CancellationToken.None);
        }

        var (subscriptionRecoveryEmail, subscriptionRecoveryTierCode) = ResolveSubscriptionCustomerFromPaystackPayload(payload);
        await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
            subscriptionRecoveryEmail,
            subscriptionRecoveryTierCode,
            "paid",
            CancellationToken.None);
        await httpContext.RequestServices
            .GetRequiredService<IGratisSubscriberEmailSequenceService>()
            .MarkPaidAsync(subscriptionRecoveryEmail, CancellationToken.None);

        logger.LogInformation(
            "Paystack subscription persisted. subscription_id={SubscriptionId}",
            persistResult.SubscriptionId);
    }

    // Acknowledge only after signature validation and durable persistence.
    return Results.Ok();
}

static string ResolvePayFastValidationFailureStage(bool signatureValid, bool serverConfirmed)
{
    if (!signatureValid && !serverConfirmed)
    {
        return "validation";
    }

    return signatureValid
        ? "server-confirmation"
        : "signature-validation";
}

static string BuildStorePageRedirectPath(
    string paymentStatus,
    string? productSlug = null,
    string? orderReference = null,
    string? message = null)
{
    var query = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["betaling"] = ResolveStorePaymentStatusQueryValue(paymentStatus)
    };

    var normalizedProductSlug = NormalizeOptionalFormText(productSlug, 120);
    if (!string.IsNullOrWhiteSpace(normalizedProductSlug))
    {
        query["produk"] = normalizedProductSlug;
    }

    var normalizedOrderReference = NormalizeOptionalFormText(orderReference, 160);
    if (!string.IsNullOrWhiteSpace(normalizedOrderReference))
    {
        query["verwysing"] = normalizedOrderReference;
    }

    var normalizedMessage = NormalizeOptionalFormText(message, 240);
    if (!string.IsNullOrWhiteSpace(normalizedMessage))
    {
        query["boodskap"] = normalizedMessage;
    }

    var path = query["betaling"] is "misluk" or "gekanselleer" ? "/winkel/afreken" : "/winkel";
    return QueryHelpers.AddQueryString(path, query);
}

static string BuildSubscriptionPaymentRedirectPath(
    string paymentStatus,
    string? planSlug,
    string? returnUrl)
{
    var query = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["betaling"] = paymentStatus,
        ["provider"] = "paystack"
    };

    var normalizedPlanSlug = NormalizeOptionalFormText(planSlug, 160);
    if (!string.IsNullOrWhiteSpace(normalizedPlanSlug))
    {
        query["plan"] = normalizedPlanSlug;
    }

    var selectedPlan = PaymentPlanCatalog.FindBySlug(normalizedPlanSlug);
    var safeReturnUrl = selectedPlan is null
        ? GetSafeStoryReturnUrl(returnUrl)
        : GetSafeCheckoutReturnUrl(returnUrl, selectedPlan);
    if (!string.IsNullOrWhiteSpace(safeReturnUrl))
    {
        query["returnUrl"] = safeReturnUrl;
    }

    return QueryHelpers.AddQueryString("/opsies", query);
}

static string BuildAbandonedCartRecoveryFailureRedirectPath(PaymentPlan plan) =>
    QueryHelpers.AddQueryString(
        "/opsies",
        new Dictionary<string, string?>
        {
            ["betaling"] = "herinnering-misluk",
            ["plan"] = plan.Slug,
            ["tier"] = plan.TierCode
        });

static void SetAbandonedCartRecoveryResponseHeaders(HttpContext httpContext)
{
    httpContext.Response.Headers.CacheControl = "private, no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    httpContext.Response.Headers.Expires = "0";
    httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
}

static string BuildAbandonedCartRecoveryCheckoutPageHtml(
    PaymentPlan plan,
    string providerName,
    string? checkoutUrl,
    PayFastCheckoutForm? payFastCheckoutForm,
    string? cspNonce)
{
    var encodedPlanName = WebUtility.HtmlEncode(plan.Name);
    var encodedProviderName = WebUtility.HtmlEncode(providerName);
    var billingPeriod = plan.BillingPeriodMonths == 12 ? "per jaar" : "per maand";
    var alternativePlanUrl = QueryHelpers.AddQueryString(
        "/opsies",
        new Dictionary<string, string?>
        {
            ["plan"] = plan.Slug
        }) + "#plan-opsies";
    var paymentControl = new StringBuilder();

    if (!string.IsNullOrWhiteSpace(checkoutUrl) &&
        Uri.TryCreate(checkoutUrl, UriKind.Absolute, out var checkoutUri) &&
        string.Equals(checkoutUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
    {
        paymentControl.AppendLine($$"""
            <a href="{{WebUtility.HtmlEncode(checkoutUri.ToString())}}" rel="nofollow noreferrer" style="display:block;width:100%;border-radius:999px;padding:15px 20px;background:#f3b23f;color:#222;font-weight:800;text-align:center;text-decoration:none;">
              Gaan voort na veilige betaling
            </a>
            """);
    }
    else if (payFastCheckoutForm is not null &&
             Uri.TryCreate(payFastCheckoutForm.ActionUrl, UriKind.Absolute, out var payFastUri) &&
             string.Equals(payFastUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
    {
        paymentControl.AppendLine($"<form action=\"{WebUtility.HtmlEncode(payFastUri.ToString())}\" method=\"post\">");
        foreach (var field in payFastCheckoutForm.Fields)
        {
            paymentControl.AppendLine(
                $"  <input type=\"hidden\" name=\"{WebUtility.HtmlEncode(field.Key)}\" value=\"{WebUtility.HtmlEncode(field.Value)}\" />");
        }

        paymentControl.AppendLine("  <button type=\"submit\" style=\"display:block;width:100%;border:0;border-radius:999px;padding:15px 20px;background:#f3b23f;color:#222;cursor:pointer;font:inherit;font-weight:800;text-align:center;\">Gaan voort na veilige betaling</button>");
        paymentControl.AppendLine("</form>");
    }

    var script = string.IsNullOrWhiteSpace(cspNonce)
        ? string.Empty
        : $$"""
          <script nonce="{{WebUtility.HtmlEncode(cspNonce)}}">
            window.addEventListener('pageshow', function (event) {
              var entries = window.performance && window.performance.getEntriesByType
                ? window.performance.getEntriesByType('navigation')
                : [];
              var navigation = entries.length > 0 ? entries[0] : null;
              if (event.persisted || (navigation && navigation.type === 'back_forward')) {
                window.location.reload();
              }
            });
          </script>
          """;

    return $$"""
        <!doctype html>
        <html lang="af">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <meta name="referrer" content="no-referrer" />
          <meta name="robots" content="noindex,nofollow,noarchive,nosnippet" />
          <title>Schink Stories | Voltooi betaling</title>
        </head>
        <body style="margin:0;background:#f4eee6;color:#222;font-family:Arial,Helvetica,sans-serif;">
          <main style="width:calc(100% - 32px);max-width:620px;margin:40px auto;">
            <section aria-labelledby="recovery-title" style="overflow:hidden;background:#fff;border-radius:24px;box-shadow:0 18px 48px rgba(41,54,48,.14);">
              <div style="display:flex;justify-content:center;padding:22px 24px;background:#2f5d50;">
                <img src="/branding/schink-logo-text.png" alt="Schink" style="display:block;width:70%;max-width:210px;height:auto;" />
              </div>
              <div style="padding:34px;">
                <p style="margin:0 0 8px;color:#c8801e;font-size:13px;font-weight:800;letter-spacing:.12em;text-transform:uppercase;">Jou plan is gereed</p>
                <h1 id="recovery-title" style="margin:0 0 12px;color:#2f5d50;font-family:Georgia,'Times New Roman',serif;font-size:clamp(30px,7vw,42px);line-height:1.08;">Voltooi jou intekening</h1>
                <p style="margin:0 0 24px;color:#545454;font-size:17px;line-height:1.6;">Kontroleer jou plan hieronder en gaan dan voort na {{encodedProviderName}} se veilige betaalblad.</p>
                <div style="margin:0 0 24px;padding:20px;border:1px solid #eadfce;border-radius:16px;background:#fffaf4;">
                  <strong style="display:block;margin-bottom:6px;color:#2f5d50;font-size:21px;">{{encodedPlanName}}</strong>
                  <span style="color:#4f4f4f;font-size:16px;">R {{plan.AmountDisplay}} {{billingPeriod}}</span>
                </div>
                {{paymentControl}}
                <a href="{{WebUtility.HtmlEncode(alternativePlanUrl)}}" style="display:block;margin-top:18px;color:#2f5d50;font-weight:700;text-align:center;text-underline-offset:3px;">Kies 'n ander plan</a>
                <p style="margin:24px 0 0;color:#696969;font-size:14px;line-height:1.55;text-align:center;">As jy van die betaalblad af terugkom, maak ons outomaties 'n vars betaalpoging gereed.</p>
              </div>
            </section>
          </main>
          {{script}}
        </body>
        </html>
        """;
}

static void SetPlanChangeConfirmationResponseHeaders(HttpContext httpContext)
{
    httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    httpContext.Response.Headers.Expires = "0";
    httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive, nosnippet";
    httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
}

static string BuildPlanChangeConfirmationPage(
    PaymentPlan plan,
    SubscriptionCheckoutAssessment assessment,
    string selectedProvider,
    string? discountCode,
    string? returnUrl,
    AntiforgeryTokenSet antiforgeryTokens,
    bool isFreeAccessCode)
{
    var currentPlan = PaymentPlanCatalog.FindByTierCode(assessment.CurrentTierCode);
    var isDowngrade = currentPlan is not null &&
        !string.Equals(currentPlan.TierCode, plan.TierCode, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(plan.TierCode, StoryAccessPolicy.StoryCornerMonthlyTierCode, StringComparison.OrdinalIgnoreCase) ||
         plan.BillingPeriodMonths < currentPlan.BillingPeriodMonths);
    var heading = isFreeAccessCode
        ? "Bevestig jou gratis toegang"
        : isDowngrade ? "Bevestig jou afgradering" : "Bevestig jou planverandering";
    var actionText = isFreeAccessCode
        ? "Pas gratis kode toe"
        : isDowngrade ? "Skeduleer afgradering" : $"Bevestig en betaal R {plan.AmountDisplay}";
    var timingMessage = isFreeAccessCode
        ? "Jou kode word eers toegepas wanneer jy die knoppie hieronder kies. As jy reeds betaal, kan jou huidige herhalende betaling tydelik gestop word volgens die kode se tydperk."
        : isDowngrade
            ? "Geen bedrag word nou gehef nie. Jou huidige toegang bly beskikbaar tot die hernuwingsdatum; die laer plan begin daarna."
            : $"R {plan.AmountDisplay} word een keer gehef nadat jy bevestig. Ons verander eers jou ou intekening nadat Paystack die betaling as suksesvol bevestig het.";
    var safetyMessage = isFreeAccessCode
        ? "Niks verander as jy teruggaan sonder om te bevestig nie."
        : "As enige latere stap misluk nadat die betaling bevestig is, vra ons outomaties 'n volle terugbetaling aan. Moenie die knoppie herhaaldelik kies terwyl verwerking aan die gang is nie.";
    if (!isFreeAccessCode && !string.IsNullOrWhiteSpace(discountCode))
    {
        safetyMessage = $"Die afslagkode word nie op hierdie bestaande planverandering toegepas nie. {safetyMessage}";
    }
    var currentPlanName = currentPlan?.ItemName ?? assessment.CurrentTierCode ?? "Geen betaalplan";
    var providerName = assessment.CurrentProvider?.Trim().ToLowerInvariant() switch
    {
        "paystack" => "Paystack",
        "payfast" => "PayFast",
        "apple" or "app_store" => "Apple App Store",
        "google" or "google_play" => "Google Play",
        _ => "Nie van toepassing nie"
    };
    var formFieldName = WebUtility.HtmlEncode(antiforgeryTokens.FormFieldName);
    var requestToken = WebUtility.HtmlEncode(antiforgeryTokens.RequestToken);
    var encodedAction = WebUtility.HtmlEncode($"/betaal/{Uri.EscapeDataString(plan.Slug)}/verander");
    var encodedProvider = WebUtility.HtmlEncode(selectedProvider);
    var encodedDiscountCode = WebUtility.HtmlEncode(discountCode?.Trim() ?? string.Empty);
    var encodedReturnUrl = WebUtility.HtmlEncode(returnUrl ?? string.Empty);

    return $$"""
        <!doctype html>
        <html lang="af">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <meta name="referrer" content="no-referrer" />
          <meta name="robots" content="noindex,nofollow,noarchive,nosnippet" />
          <title>Schink Stories | {{WebUtility.HtmlEncode(heading)}}</title>
        </head>
        <body style="margin:0;background:#f4eee6;color:#222;font-family:Arial,Helvetica,sans-serif;">
          <main style="width:calc(100% - 32px);max-width:620px;margin:40px auto;">
            <section aria-labelledby="plan-change-title" style="overflow:hidden;background:#fff;border-radius:24px;box-shadow:0 18px 48px rgba(41,54,48,.14);">
              <div style="display:flex;justify-content:center;padding:22px 24px;background:#2f5d50;">
                <img src="/branding/schink-logo-text.png" alt="Schink" style="display:block;width:70%;max-width:210px;height:auto;" />
              </div>
              <div style="padding:clamp(24px,6vw,36px);">
                <p style="margin:0 0 8px;color:#c8801e;font-size:13px;font-weight:800;letter-spacing:.12em;text-transform:uppercase;">Kontroleer voor jy voortgaan</p>
                <h1 id="plan-change-title" style="margin:0 0 12px;color:#2f5d50;font-family:Georgia,'Times New Roman',serif;font-size:clamp(30px,7vw,42px);line-height:1.08;">{{WebUtility.HtmlEncode(heading)}}</h1>
                <p style="margin:0 0 22px;color:#545454;font-size:17px;line-height:1.6;">{{WebUtility.HtmlEncode(timingMessage)}}</p>
                <div style="margin:0 0 20px;padding:20px;border:1px solid #eadfce;border-radius:16px;background:#fffaf4;">
                  <p style="margin:0 0 10px;color:#696969;font-size:14px;">Huidige plan: <strong style="color:#2f5d50;">{{WebUtility.HtmlEncode(currentPlanName)}}</strong> · {{WebUtility.HtmlEncode(providerName)}}</p>
                  <strong style="display:block;margin-bottom:6px;color:#2f5d50;font-size:21px;">Nuwe plan: {{WebUtility.HtmlEncode(plan.ItemName)}}</strong>
                  <span style="color:#4f4f4f;font-size:16px;">{{(isFreeAccessCode ? "Geen nuwe betaling" : $"R {WebUtility.HtmlEncode(plan.AmountDisplay)}")}}</span>
                </div>
                <p style="margin:0 0 22px;padding:14px 16px;border-radius:12px;background:#edf6f2;color:#315b50;font-size:14px;line-height:1.55;">{{WebUtility.HtmlEncode(safetyMessage)}}</p>
                <form method="post" action="{{encodedAction}}">
                  <input type="hidden" name="{{formFieldName}}" value="{{requestToken}}" />
                  <input type="hidden" name="provider" value="{{encodedProvider}}" />
                  <input type="hidden" name="discountCode" value="{{encodedDiscountCode}}" />
                  <input type="hidden" name="returnUrl" value="{{encodedReturnUrl}}" />
                  <button type="submit" style="width:100%;border:0;border-radius:12px;background:#f3b23f;color:#222;cursor:pointer;font:inherit;font-weight:800;padding:15px 18px;">{{WebUtility.HtmlEncode(actionText)}}</button>
                </form>
                <a href="/opsies#plan-opsies" style="display:block;margin-top:18px;color:#2f5d50;font-weight:700;text-align:center;text-underline-offset:3px;">Kies 'n ander plan</a>
              </div>
            </section>
          </main>
        </body>
        </html>
        """;
}

static string BuildPlanChangeRedirectPath(
    SubscriptionPlanChangeResult result,
    PaymentPlan plan,
    string? returnUrl = null)
{
    var paymentStatus = string.Equals(result.ResolutionStatus, "refunded", StringComparison.OrdinalIgnoreCase)
        ? "plan-terugbetaal"
        : result.IsPending
        ? string.Equals(result.ResolutionStatus, "refund_pending", StringComparison.OrdinalIgnoreCase)
            ? "plan-terugbetaling"
            : "plan-verwerk"
        : result.IsSuccess
        ? result.ChangeType switch
        {
            "upgrade" => "plan-opgradeer",
            "downgrade" => "plan-afgradeer",
            _ => "plan-verander"
        }
        : "plan-verander-misluk";
    var query = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["betaling"] = paymentStatus,
        ["tier"] = plan.TierCode,
        ["plan"] = plan.Slug
    };

    if (!result.IsSuccess && !result.IsPending &&
        !string.Equals(result.ResolutionStatus, "refunded", StringComparison.OrdinalIgnoreCase))
    {
        query["planFout"] = ResolvePlanChangeFailureCode(result.ErrorMessage);
    }

    if (!string.IsNullOrWhiteSpace(returnUrl))
    {
        query["returnUrl"] = returnUrl;
    }

    return QueryHelpers.AddQueryString("/opsies", query);
}

static string BuildUpgradeWarningRedirectPath(
    SubscriptionCheckoutAssessment assessment,
    PaymentPlan plan,
    string selectedProvider,
    string? discountCode,
    string? returnUrl)
{
    var query = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["betaling"] = "opgradeer-waarskuwing",
        ["oorgang"] = assessment.TransitionKind,
        ["plan"] = plan.Slug,
        ["tier"] = plan.TierCode,
        ["provider"] = selectedProvider,
        ["huidigeVerskaffer"] = assessment.CurrentProvider,
        ["huidigeTier"] = assessment.CurrentTierCode,
        ["kanOutomatiesKanselleer"] = assessment.CanAutomaticallyCancelCurrentProvider ? "true" : "false"
    };

    if (assessment.CurrentAccessEndsAtUtc is not null)
    {
        query["toegangTot"] = assessment.CurrentAccessEndsAtUtc.Value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    if (!string.IsNullOrWhiteSpace(discountCode))
    {
        query["discountCode"] = discountCode.Trim();
    }

    if (!string.IsNullOrWhiteSpace(returnUrl))
    {
        query["returnUrl"] = returnUrl;
    }

    return QueryHelpers.AddQueryString("/opsies", query);
}

static string ResolvePlanChangeFailureCode(string? errorMessage)
{
    if (string.IsNullOrWhiteSpace(errorMessage))
    {
        return "tegnies";
    }

    if (errorMessage.Contains("aktiewe betaalde intekening", StringComparison.OrdinalIgnoreCase))
    {
        return "geen-aktiewe-plan";
    }

    if (errorMessage.Contains("terugbetaling", StringComparison.OrdinalIgnoreCase))
    {
        return "terugbetaling";
    }

    if (errorMessage.Contains("betaalverskaffer", StringComparison.OrdinalIgnoreCase) ||
        errorMessage.Contains("Paystack-intekening", StringComparison.OrdinalIgnoreCase))
    {
        return "verskaffer";
    }

    if (errorMessage.Contains("verwerk reeds", StringComparison.OrdinalIgnoreCase) ||
        errorMessage.Contains("oomblik", StringComparison.OrdinalIgnoreCase))
    {
        return "verwerk";
    }

    return "tegnies";
}

static async Task<IResult?> TryRedirectRecoveredPaystackSubscriptionAsync(
    PaymentPlan plan,
    string customerEmail,
    string? returnUrl,
    PaystackCheckoutService paystackCheckoutService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IAbandonedCartRecoveryService abandonedCartRecoveryService,
    ILogger logger,
    HttpContext httpContext)
{
    if (string.IsNullOrWhiteSpace(customerEmail))
    {
        return null;
    }

    var recoveryResult = await paystackCheckoutService.TryRecoverPaidCheckoutSessionAsync(
        plan,
        customerEmail,
        httpContext.RequestAborted);
    if (!recoveryResult.IsRecovered)
    {
        return null;
    }

    if (string.IsNullOrWhiteSpace(recoveryResult.RawPayload))
    {
        logger.LogWarning(
            "Recovered Paystack checkout had no raw verify payload. plan={PlanSlug} reference={Reference} email={Email}",
            plan.Slug,
            recoveryResult.Reference,
            customerEmail);
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan.Slug, returnUrl));
    }

    var payload = TryBuildPaystackChargeSuccessPayload(recoveryResult.RawPayload);
    if (payload is null)
    {
        logger.LogWarning(
            "Recovered Paystack checkout payload could not be converted. plan={PlanSlug} reference={Reference} email={Email}",
            plan.Slug,
            recoveryResult.Reference,
            customerEmail);
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan.Slug, returnUrl));
    }

    var persistResult = await subscriptionLedgerService.RecordRecoveredPaystackEventAsync(payload, httpContext.RequestAborted);
    if (!persistResult.IsSuccess)
    {
        logger.LogWarning(
            "Recovered Paystack checkout persistence failed. plan={PlanSlug} reference={Reference} email={Email} error={Error}",
            plan.Slug,
            recoveryResult.Reference,
            customerEmail,
            persistResult.ErrorMessage);
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan.Slug, returnUrl));
    }

    if (persistResult.IsCardVerification)
    {
        return Results.Redirect("/intekening-en-betaling");
    }
    if (persistResult.IsDeferred)
    {
        return Results.Redirect(BuildSubscriptionPaymentRedirectPath("verwerk", plan.Slug, returnUrl));
    }

    if (!string.IsNullOrWhiteSpace(recoveryResult.Reference))
    {
        await paystackCheckoutService.MarkCheckoutSessionStatusAsync(
            recoveryResult.Reference,
            "paid",
            httpContext.RequestAborted);
        await abandonedCartRecoveryService.ResolveByCheckoutReferenceAsync(
            "subscription",
            recoveryResult.Reference,
            "paid",
            CancellationToken.None);
    }

    await abandonedCartRecoveryService.ResolveSubscriptionRecoveriesAsync(
        recoveryResult.CustomerEmail ?? customerEmail,
        plan.TierCode,
        "paid",
        CancellationToken.None);
    await httpContext.RequestServices
        .GetRequiredService<IGratisSubscriberEmailSequenceService>()
        .MarkPaidAsync(recoveryResult.CustomerEmail ?? customerEmail, CancellationToken.None);

    logger.LogInformation(
        "Recovered paid Paystack checkout before retry. plan={PlanSlug} reference={Reference} email={Email}",
        plan.Slug,
        recoveryResult.Reference,
        customerEmail);
    return Results.Redirect(ResolveSuccessfulSubscriptionPaymentReturnPath(plan.Slug, returnUrl));
}

static string ResolveSuccessfulSubscriptionPaymentReturnPath(string? planSlug, string? returnUrl)
{
    var selectedPlan = PaymentPlanCatalog.FindBySlug(NormalizeOptionalFormText(planSlug, 160));
    var safeReturnUrl = selectedPlan is null
        ? GetSafeStoryReturnUrl(returnUrl)
        : GetSafeCheckoutReturnUrl(returnUrl, selectedPlan);

    return safeReturnUrl ?? "/luister";
}

static bool IsSuccessfulPaystackTransactionStatus(string? status) =>
    string.Equals(status, "success", StringComparison.OrdinalIgnoreCase);

static string MapPaystackCheckoutSessionStatus(string? transactionStatus)
{
    if (string.Equals(transactionStatus, "success", StringComparison.OrdinalIgnoreCase))
    {
        return "paid";
    }

    if (string.Equals(transactionStatus, "failed", StringComparison.OrdinalIgnoreCase))
    {
        return "failed";
    }

    if (string.Equals(transactionStatus, "abandoned", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transactionStatus, "cancelled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transactionStatus, "canceled", StringComparison.OrdinalIgnoreCase))
    {
        return "cancelled";
    }

    return "pending";
}

static string? TryBuildPaystackChargeSuccessPayload(string verifyPayload)
{
    try
    {
        using var document = JsonDocument.Parse(verifyPayload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("status", out var statusElement) ||
            statusElement.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("event", "charge.success");
            writer.WritePropertyName("data");
            dataElement.WriteTo(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
    catch (JsonException)
    {
        return null;
    }
}

static string ResolveStorePaymentStatusQueryValue(string? paymentStatus) =>
    paymentStatus?.Trim().ToLowerInvariant() switch
    {
        "paid" => "sukses",
        "success" => "sukses",
        "sukses" => "sukses",
        "cancelled" => "gekanselleer",
        "canceled" => "gekanselleer",
        "abandoned" => "gekanselleer",
        "gekanselleer" => "gekanselleer",
        "failed" => "misluk",
        "misluk" => "misluk",
        "pending" => "verwerk",
        "processing" => "verwerk",
        "verwerk" => "verwerk",
        _ => "verwerk"
    };

static string? ResolveStorePaymentReference(string? reference, string? trxref, string? orderReference)
{
    foreach (var candidate in new[] { reference, trxref, orderReference })
    {
        var normalized = NormalizeOptionalFormText(candidate, 160);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized;
        }
    }

    return null;
}

static bool IsStorePaystackWebhookPayload(string payloadJson)
{
    if (string.IsNullOrWhiteSpace(payloadJson))
    {
        return false;
    }

    try
    {
        using var document = JsonDocument.Parse(payloadJson);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!data.TryGetProperty("metadata", out var metadata) ||
            metadata.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return string.Equals(
            TryReadJsonString(metadata, "checkout_kind"),
            "store",
            StringComparison.OrdinalIgnoreCase);
    }
    catch (JsonException)
    {
        return false;
    }
}

static (string? Email, string? TierCode) ResolveSubscriptionCustomerFromPaystackPayload(string payloadJson)
{
    if (string.IsNullOrWhiteSpace(payloadJson))
    {
        return (null, null);
    }

    try
    {
        using var document = JsonDocument.Parse(payloadJson);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        var email = TryReadNestedJsonString(data, "customer", "email");
        string? tierCode = null;
        if (data.TryGetProperty("metadata", out var metadata) &&
            metadata.ValueKind == JsonValueKind.Object)
        {
            tierCode = TryReadJsonString(metadata, "tier_code");
        }

        return (email, tierCode);
    }
    catch (JsonException)
    {
        return (null, null);
    }
}

static async Task TryNotifyPaidStoreOrderAsync(
    StoreOrderPaymentUpdateResult updateResult,
    IStoreOrderNotificationService notificationService,
    ILogger logger,
    CancellationToken cancellationToken)
{
    if (!updateResult.IsSuccess ||
        updateResult.Order is null ||
        !updateResult.StatusChanged ||
        updateResult.WasAlreadyPaid ||
        !string.Equals(updateResult.Order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
    {
        return;
    }

    try
    {
        await notificationService.SendPaidOrderNotificationAsync(updateResult.Order, cancellationToken);
    }
    catch (Exception exception)
    {
        logger.LogWarning(
            exception,
            "Store paid notification failed. reference={Reference}",
            updateResult.Order.OrderReference);
    }

    try
    {
        await notificationService.SendCustomerOrderConfirmationAsync(updateResult.Order, cancellationToken);
    }
    catch (Exception exception)
    {
        logger.LogWarning(
            exception,
            "Store customer confirmation failed. reference={Reference}",
            updateResult.Order.OrderReference);
    }
}

static string? NormalizeOptionalFormText(string? value, int maxLength)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var normalized = value.Trim();
    return normalized.Length > maxLength
        ? normalized[..maxLength]
        : normalized;
}

static string? TryReadJsonString(JsonElement element, string propertyName)
{
    if (element.ValueKind != JsonValueKind.Object ||
        !element.TryGetProperty(propertyName, out var node))
    {
        return null;
    }

    return node.ValueKind switch
    {
        JsonValueKind.String => node.GetString(),
        JsonValueKind.Number => node.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };
}

static string? TryReadNestedJsonString(JsonElement element, string firstProperty, string secondProperty)
{
    if (element.ValueKind != JsonValueKind.Object ||
        !element.TryGetProperty(firstProperty, out var nested))
    {
        return null;
    }

    return TryReadJsonString(nested, secondProperty);
}

static bool CanMapLegacyStorySlug(string? slug)
{
    if (string.IsNullOrWhiteSpace(slug))
    {
        return false;
    }

    if (slug.IndexOf('/') >= 0)
    {
        return false;
    }

    if (slug.Contains('.', StringComparison.Ordinal))
    {
        return false;
    }

    var normalized = slug.Trim().ToLowerInvariant();
    return normalized switch
    {
        "api" => false,
        "betaal" => false,
        "error" => false,
        "gratis" => false,
        "intekening-en-betaling" => false,
        "intekening-en-betaaling" => false,
        "luister" => false,
        "media" => false,
        "meer-oor-ons" => false,
        "not-found" => false,
        "opsies" => false,
        "robots.txt" => false,
        "sitemap.xml" => false,
        "soek" => false,
        "teken-in" => false,
        "teken-op" => false,
        "teken-uit" => false,
        _ => true
    };
}

static bool TryResolveLocalAudioPath(string contentRootPath, string? audioObjectKey, out string audioFilePath)
{
    audioFilePath = string.Empty;
    if (string.IsNullOrWhiteSpace(audioObjectKey))
    {
        return false;
    }

    var storiesRoot = Path.GetFullPath(Path.Combine(contentRootPath, "Stories"));
    var storiesRootWithSeparator = storiesRoot.EndsWith(Path.DirectorySeparatorChar)
        ? storiesRoot
        : $"{storiesRoot}{Path.DirectorySeparatorChar}";
    var combinedPath = Path.Combine(storiesRoot, audioObjectKey.Replace('/', Path.DirectorySeparatorChar));
    var fullPath = Path.GetFullPath(combinedPath);
    var isInsideStoriesRoot = fullPath.StartsWith(storiesRootWithSeparator, StringComparison.OrdinalIgnoreCase)
        || string.Equals(fullPath, storiesRoot, StringComparison.OrdinalIgnoreCase);
    if (!isInsideStoriesRoot)
    {
        return false;
    }

    audioFilePath = fullPath;
    return true;
}

static bool TryBuildHttpsPublicBaseUri(string? publicBaseUrl, out Uri publicBaseUri)
{
    publicBaseUri = default!;
    if (string.IsNullOrWhiteSpace(publicBaseUrl))
    {
        return false;
    }

    var candidate = publicBaseUrl.Trim();
    if (!candidate.Contains("://", StringComparison.Ordinal))
    {
        candidate = $"https://{candidate.TrimStart('/')}";
    }

    if (!candidate.EndsWith("/", StringComparison.Ordinal))
    {
        candidate = $"{candidate}/";
    }

    if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsedBaseUri) ||
        parsedBaseUri is null ||
        !string.Equals(parsedBaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        string.IsNullOrWhiteSpace(parsedBaseUri.Host))
    {
        return false;
    }

    publicBaseUri = parsedBaseUri;
    return true;
}

static void LogCloudflareR2Configuration(WebApplication app)
{
    var options = app.Services.GetRequiredService<IOptions<CloudflareR2Options>>().Value;
    var logger = app.Logger;

    var hasUploadCredentials =
        !string.IsNullOrWhiteSpace(options.AccountId) &&
        !string.IsNullOrWhiteSpace(options.BucketName) &&
        !string.IsNullOrWhiteSpace(options.AccessKeyId) &&
        !string.IsNullOrWhiteSpace(options.SecretAccessKey);

    if (!hasUploadCredentials)
    {
        logger.LogWarning("Cloudflare R2 upload credentials are incomplete. Admin media uploads to R2 will fail until AccountId, BucketName, AccessKeyId, and SecretAccessKey are configured.");
    }

    if (string.IsNullOrWhiteSpace(options.PrivateMediaBucketName))
    {
        logger.LogWarning("PrivateMediaBucketName is missing. Legacy playback is enabled and new story media uploads are disabled.");
    }
    else if (options.PrivateMediaBucketName.Trim().Equals(options.BucketName.Trim(), StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("The private media bucket must be separate from the public R2 asset bucket.");
    }

    if (!TryBuildHttpsPublicBaseUri(options.PublicBaseUrl, out var publicBaseUri))
    {
        logger.LogWarning("Cloudflare R2 PublicBaseUrl is missing or invalid. Public story media playback and image delivery may fail.");
        return;
    }

    if (publicBaseUri.Host.EndsWith(".r2.dev", StringComparison.OrdinalIgnoreCase))
    {
        logger.LogWarning("Cloudflare R2 PublicBaseUrl is using the managed r2.dev domain ({PublicBaseUrl}). Cloudflare documents r2.dev as a testing endpoint with variable throttling; switch to a custom domain for production media delivery.", options.PublicBaseUrl);
    }
}

static void LogPostHogConfiguration(WebApplication app, PostHogSettings settings)
{
    var logger = app.Logger;

    if (settings.IsConfigured)
    {
        if (!LooksLikePublicPostHogProjectApiKey(settings.ProjectApiKey))
        {
            logger.LogWarning("PostHog analytics is configured, but the exposed client key does not match the expected public project key format. Verify that a browser-safe project key is configured rather than a private credential.");
        }

        logger.LogInformation("PostHog analytics is configured with host {PostHogHostUrl}.", settings.HostUrl);
        return;
    }

    if (settings.HasAnyValue)
    {
        logger.LogWarning(
            "PostHog analytics configuration is incomplete. Host configured={HasHost}, api key configured={HasApiKey}.",
            !string.IsNullOrWhiteSpace(settings.HostUrl),
            !string.IsNullOrWhiteSpace(settings.ProjectApiKey));
        return;
    }

    logger.LogInformation("PostHog analytics is not configured.");
}

static bool LooksLikePublicPostHogProjectApiKey(string? apiKey) =>
    !string.IsNullOrWhiteSpace(apiKey) &&
    apiKey.StartsWith("phc_", StringComparison.OrdinalIgnoreCase);

static string ResolveAudioMimeType(string? configuredContentType, string? audioObjectKey)
{
    if (!string.IsNullOrWhiteSpace(configuredContentType))
    {
        return configuredContentType.Trim();
    }

    var extension = Path.GetExtension(audioObjectKey ?? string.Empty).ToLowerInvariant();
    return extension switch
    {
        ".mp3" => "audio/mpeg",
        ".mpeg" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        _ => "audio/mpeg"
    };
}

static string ResolveImageMimeType(string? sourcePath)
{
    var extension = Path.GetExtension(sourcePath ?? string.Empty).ToLowerInvariant();
    return extension switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".avif" => "image/avif",
        _ => "image/jpeg"
    };
}

static async Task<AuthCookieSignInResult> SignInUserAsync(
    HttpContext httpContext,
    string email,
    IAuthSessionService authSessionService,
    IAdminManagementService adminManagementService,
    ISubscriptionLedgerService subscriptionLedgerService,
    IWordPressMigrationService wordPressMigrationService)
{
    try
    {
        await wordPressMigrationService.SyncImportedUserProfileAndAccessAsync(email, httpContext.RequestAborted);
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
    {
        var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AuthCookieSignIn");
        logger.LogWarning(exception, "WordPress imported profile sync failed for {Email}.", email);
    }

    await subscriptionLedgerService.UpdateSubscriberLastLoginAsync(
        email,
        DateTimeOffset.UtcNow,
        httpContext.RequestAborted);

    var sessionIssueResult = await authSessionService.IssueSessionAsync(
        email,
        httpContext.Request.Headers.UserAgent.ToString(),
        httpContext.Connection.RemoteIpAddress?.ToString(),
        IsWebsiteBrowserRequest(httpContext),
        httpContext.RequestAborted);
    if (!sessionIssueResult.IsSuccess || sessionIssueResult.SessionId == Guid.Empty)
    {
        return new AuthCookieSignInResult(
            false,
            sessionIssueResult.ErrorMessage ?? "Kon nie nou jou sessie begin nie. Probeer asseblief weer.");
    }

    var subscriberProfile = await subscriptionLedgerService.GetSubscriberProfileAsync(email, httpContext.RequestAborted);
    var displayName = subscriberProfile?.DisplayName;
    if (string.IsNullOrWhiteSpace(displayName))
    {
        var firstName = subscriberProfile?.FirstName;
        var lastName = subscriberProfile?.LastName;
        displayName = $"{firstName} {lastName}".Trim();
    }

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, email),
        new(ClaimTypes.Name, string.IsNullOrWhiteSpace(displayName) ? email : displayName),
        new(ClaimTypes.Email, email),
        new(AuthSessionIdClaimType, sessionIssueResult.SessionId.ToString("D"))
    };

    if (!string.IsNullOrWhiteSpace(subscriberProfile?.FirstName))
    {
        claims.Add(new Claim("first_name", subscriberProfile.FirstName));
    }

    if (!string.IsNullOrWhiteSpace(subscriberProfile?.LastName))
    {
        claims.Add(new Claim("last_name", subscriberProfile.LastName));
    }

    if (!string.IsNullOrWhiteSpace(subscriberProfile?.DisplayName))
    {
        claims.Add(new Claim("display_name", subscriberProfile.DisplayName));
    }

    if (!string.IsNullOrWhiteSpace(subscriberProfile?.MobileNumber))
    {
        claims.Add(new Claim("mobile_number", subscriberProfile.MobileNumber));
    }

    if (!string.IsNullOrWhiteSpace(subscriberProfile?.ProfileImageUrl))
    {
        claims.Add(new Claim("profile_image_url", subscriberProfile.ProfileImageUrl));
        claims.Add(new Claim("avatar_url", subscriberProfile.ProfileImageUrl));
    }

    var isAdminUser = await adminManagementService.IsAdminAsync(email, httpContext.RequestAborted);
    if (isAdminUser)
    {
        claims.Add(new Claim(ClaimTypes.Role, AdminRoleName));
    }

    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    var authProperties = new AuthenticationProperties
    {
        IsPersistent = true,
        AllowRefresh = true,
        ExpiresUtc = DateTimeOffset.UtcNow.AddDays(sessionIssueResult.SessionLifetimeDays)
    };

    await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProperties);
    httpContext.User = principal;
    return new AuthCookieSignInResult(true);
}

static async Task RevokeCurrentUserSessionAsync(HttpContext httpContext, IAuthSessionService authSessionService)
{
    if (!(httpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return;
    }

    var signedInEmail = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
                       ?? httpContext.User.Identity?.Name;
    var sessionIdValue = httpContext.User.FindFirst(AuthSessionIdClaimType)?.Value;
    if (string.IsNullOrWhiteSpace(signedInEmail) ||
        !Guid.TryParse(sessionIdValue, out var sessionId))
    {
        return;
    }

    await authSessionService.RevokeSessionAsync(signedInEmail, sessionId, httpContext.RequestAborted);
}

static int NormalizeSessionLifetimeDays(int sessionLifetimeDays)
{
    return Math.Clamp(sessionLifetimeDays, 1, 90);
}

static async Task<bool> HasAccessToResourceDocumentAsync(
    ISubscriptionLedgerService subscriptionLedgerService,
    string? signedInEmail,
    string? requiredTierCode,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return false;
    }

    var normalizedRequiredTierCode = requiredTierCode?.Trim().ToLowerInvariant();
    if (string.IsNullOrWhiteSpace(normalizedRequiredTierCode))
    {
        return true;
    }

    if (StoryAccessPolicy.AllStoriesTierCodes.Any(tierCode =>
            string.Equals(normalizedRequiredTierCode, tierCode, StringComparison.OrdinalIgnoreCase)))
    {
        var allStoriesChecks = StoryAccessPolicy.AllStoriesTierCodes
            .Select(tierCode => subscriptionLedgerService.HasActiveSubscriptionForTierAsync(
                signedInEmail,
                tierCode,
                cancellationToken))
            .ToArray();
        var allStoriesResults = await Task.WhenAll(allStoriesChecks);
        return allStoriesResults.Any(result => result);
    }

    return await subscriptionLedgerService.HasActiveSubscriptionForTierAsync(
        signedInEmail,
        normalizedRequiredTierCode,
        cancellationToken);
}

static string BuildPublicAbsoluteUrl(SiteOptions siteOptions, string path)
{
    var normalizedPath = path.StartsWith("/", StringComparison.Ordinal) ? path : $"/{path}";
    var publicBaseUrl = NormalizePublicBaseUrl(siteOptions.PublicBaseUrl);
    return $"{publicBaseUrl}{normalizedPath}";
}

static Uri BuildPublicAbsoluteRequestUri(SiteOptions siteOptions, HttpRequest request)
{
    var publicBaseUri = new Uri(NormalizePublicBaseUrl(siteOptions.PublicBaseUrl), UriKind.Absolute);
    var path = request.PathBase.Add(request.Path).ToString();
    var normalizedPath = string.IsNullOrWhiteSpace(path) ? "/" : path;
    var absoluteUrl = new Uri(publicBaseUri, $"{normalizedPath}{request.QueryString}");
    return absoluteUrl;
}

static string BuildRequestAbsoluteUrl(HttpRequest request, string path)
{
    var normalizedPath = path.StartsWith("/", StringComparison.Ordinal) ? path : $"/{path}";
    return $"{request.Scheme}://{request.Host}{request.PathBase}{normalizedPath}";
}

static string NormalizePublicBaseUrl(string? publicBaseUrl)
{
    var normalized = string.IsNullOrWhiteSpace(publicBaseUrl)
        ? "https://www.schink.co.za"
        : publicBaseUrl.Trim();
    return normalized.TrimEnd('/');
}

static (string FirstName, string LastName) SplitRecoveryName(string? name)
{
    if (string.IsNullOrWhiteSpace(name))
    {
        return ("Ouer", "Schink");
    }

    var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0)
    {
        return ("Ouer", "Schink");
    }

    if (parts.Length == 1)
    {
        return (parts[0], "Ouer");
    }

    return (parts[0], string.Join(' ', parts.Skip(1)));
}

static string BuildGoogleAuthErrorRedirectPath(string? message)
{
    var safeMessage = string.IsNullOrWhiteSpace(message)
        ? "Google-aanmelding het misluk. Probeer asseblief weer."
        : message.Trim();

    return QueryHelpers.AddQueryString("/teken-in", "oauthError", safeMessage);
}

static bool IsMobileGoogleCustomSchemeCallback(string? callback)
{
    return string.Equals(callback, "custom-scheme", StringComparison.OrdinalIgnoreCase);
}

static string BuildMobileGoogleCustomSchemeCallbackUrl(QueryString queryString)
{
    return queryString.HasValue
        ? $"{MobileGoogleCustomSchemeCallbackUrl}{queryString.Value}"
        : MobileGoogleCustomSchemeCallbackUrl;
}

static string BuildMobileGoogleAuthCallbackUrl(string? token, string? errorMessage, bool useCustomSchemeCallback = false)
{
    var callbackUrl = useCustomSchemeCallback
        ? MobileGoogleCustomSchemeCallbackUrl
        : MobileGoogleCallbackUrl;

    if (!string.IsNullOrWhiteSpace(token))
    {
        return QueryHelpers.AddQueryString(callbackUrl, "token", token);
    }

    var safeMessage = string.IsNullOrWhiteSpace(errorMessage)
        ? "Google-aanmelding het misluk. Probeer asseblief weer."
        : errorMessage.Trim();

    return QueryHelpers.AddQueryString(callbackUrl, "error", safeMessage);
}

static string BuildPasswordRecoveryErrorRedirectPath(string? message)
{
    var safeMessage = string.IsNullOrWhiteSpace(message)
        ? "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan."
        : message.Trim();
    var fragment = new QueryString()
        .Add("type", "recovery")
        .Add("error_description", safeMessage)
        .ToUriComponent()
        .TrimStart('?');

    return $"/herstel-wagwoord#{fragment}";
}

static string ResolvePasswordRecoveryRedirectPath(string? next)
{
    var safeNext = GetSafeAuthReturnUrl(next);
    return string.Equals(safeNext, "/account/update-password", StringComparison.OrdinalIgnoreCase)
        ? "/herstel-wagwoord"
        : safeNext is not null && safeNext.StartsWith("/herstel-wagwoord", StringComparison.OrdinalIgnoreCase)
            ? safeNext
            : "/herstel-wagwoord";
}

static string BuildPasswordRecoverySessionRedirectPath(
    string recoveryPath,
    string accessToken,
    string? refreshToken,
    string type)
{
    var fragment = new QueryString()
        .Add("access_token", accessToken)
        .Add("refresh_token", refreshToken ?? string.Empty)
        .Add("type", type)
        .ToUriComponent()
        .TrimStart('?');

    return $"{recoveryPath}#{fragment}";
}

static bool ShouldUseImplicitGoogleAuthFlow(string? flowType, string? userAgent) =>
    string.Equals(flowType, "implicit", StringComparison.OrdinalIgnoreCase) ||
    IsOldSafariUserAgent(userAgent);

static bool HasImplicitGoogleAuthSession(HttpRequest request) =>
    request.Query.TryGetValue("access_token", out var accessToken) &&
    !string.IsNullOrWhiteSpace(accessToken.ToString());

static bool IsOldSafariUserAgent(string? userAgent)
{
    var safariVersion = GetSafariMajorVersion(userAgent);
    return safariVersion is not null && safariVersion.Value < 15;
}

static int? GetSafariMajorVersion(string? userAgent)
{
    if (!IsSafariUserAgent(userAgent))
    {
        return null;
    }

    var match = Regex.Match(userAgent!, @"Version/(?<major>\d+)(?:\.\d+)?", RegexOptions.IgnoreCase);
    if (!match.Success)
    {
        return null;
    }

    return int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var majorVersion)
        ? majorVersion
        : null;
}

static bool IsSafariUserAgent(string? userAgent)
{
    if (string.IsNullOrWhiteSpace(userAgent))
    {
        return false;
    }

    return userAgent.Contains("Safari", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("Chrome", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("Chromium", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("CriOS", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("Edg", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("OPR", StringComparison.OrdinalIgnoreCase) &&
           !userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase);
}

static void ClearGooglePkceCookie(HttpContext httpContext)
{
    httpContext.Response.Cookies.Delete(
        GooglePkceCookieName,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/auth/callback"
        });
}

static void ClearMobileGooglePkceCookie(HttpContext httpContext)
{
    httpContext.Response.Cookies.Delete(
        MobileGooglePkceCookieName,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/auth/mobile/google/callback"
        });
}

static string? GetSafeAuthReturnUrl(string? returnUrl)
{
    var normalizedReturnUrl = NormalizeAuthReturnUrl(returnUrl);
    if (string.IsNullOrWhiteSpace(normalizedReturnUrl))
    {
        return null;
    }

    if (!normalizedReturnUrl.StartsWith("/", StringComparison.Ordinal) ||
        normalizedReturnUrl.StartsWith("//", StringComparison.Ordinal) ||
        normalizedReturnUrl.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase) ||
        IsAuthEntryPath(normalizedReturnUrl))
    {
        return null;
    }

    return normalizedReturnUrl;
}

static bool IsAuthEntryPath(string path) =>
    path.StartsWith("/teken-in", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith("/teken-op", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith("/herstel-wagwoord", StringComparison.OrdinalIgnoreCase);

static string? NormalizeAuthReturnUrl(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var candidate = value.Trim();
    for (var index = 0; index < 2; index++)
    {
        if (candidate.StartsWith("/", StringComparison.Ordinal))
        {
            break;
        }

        if (!candidate.Contains('%', StringComparison.Ordinal))
        {
            break;
        }

        try
        {
            candidate = Uri.UnescapeDataString(candidate);
        }
        catch
        {
            break;
        }
    }

    return candidate;
}

static string? ValidateSignInRequest(string? email, string? password)
{
    if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !IsValidEmail(email))
    {
        return "Gebruik asseblief 'n geldige e-posadres.";
    }

    if (string.IsNullOrWhiteSpace(password) || password.Length is < 6 or > 200)
    {
        return "Jou wagwoord moet tussen 6 en 200 karakters wees.";
    }

    return null;
}

static string? ValidateSignUpRequest(AuthSignUpApiRequest request)
{
    if (string.IsNullOrWhiteSpace(request.FirstName) || request.FirstName.Length > 80)
    {
        return "Vul asseblief jou voornaam in.";
    }

    if (!string.IsNullOrWhiteSpace(request.LastName) && request.LastName.Length > 80)
    {
        return "Jou van mag nie langer as 80 karakters wees nie.";
    }

    if (!string.IsNullOrWhiteSpace(request.DisplayName) && request.DisplayName.Length > 120)
    {
        return "Jou publieke naam mag nie langer as 120 karakters wees nie.";
    }

    if (!string.IsNullOrWhiteSpace(request.MobileNumber) && !IsValidMobileNumber(request.MobileNumber))
    {
        return "Gebruik asseblief 'n geldige selfoonnommer.";
    }

    if (!string.IsNullOrWhiteSpace(request.SelectedTierCode) &&
        (request.SelectedTierCode.Length > 80 || !Regex.IsMatch(request.SelectedTierCode, "^[A-Za-z0-9_]+$")))
    {
        return "Kies asseblief 'n geldige intekeningsoort.";
    }

    if (!string.IsNullOrWhiteSpace(request.DiscountCode) && request.DiscountCode.Length > 80)
    {
        return "Jou kode mag nie langer as 80 karakters wees nie.";
    }

    return ValidateSignInRequest(request.Email, request.Password);
}

static string? ValidatePasswordResetRequest(string? email)
{
    if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !IsValidEmail(email))
    {
        return "Gebruik asseblief 'n geldige e-posadres.";
    }

    return null;
}

static string? ValidatePasswordResetCompletion(AuthPasswordResetCompleteApiRequest request)
{
    if (string.IsNullOrWhiteSpace(request.AccessToken) || string.IsNullOrWhiteSpace(request.RefreshToken))
    {
        return "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.";
    }

    if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 6 or > 200)
    {
        return "Jou wagwoord moet tussen 6 en 200 karakters wees.";
    }

    return null;
}

static string? ValidatePasswordChangeRequest(string? currentEmail, AuthPasswordChangeApiRequest request)
{
    if (string.IsNullOrWhiteSpace(currentEmail) || !IsValidEmail(currentEmail))
    {
        return "Jy moet ingeteken wees om jou wagwoord te verander.";
    }

    if (string.IsNullOrWhiteSpace(request.CurrentPassword) || request.CurrentPassword.Length is < 6 or > 200)
    {
        return "Vul asseblief jou huidige wagwoord in.";
    }

    if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length is < 6 or > 200)
    {
        return "Jou nuwe wagwoord moet tussen 6 en 200 karakters wees.";
    }

    if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
    {
        return "Kies asseblief 'n nuwe wagwoord wat van jou huidige wagwoord verskil.";
    }

    return null;
}

static string? ValidateEmailChangeRequest(string? currentEmail, AuthEmailChangeRequestApiRequest request)
{
    if (string.IsNullOrWhiteSpace(currentEmail) || !IsValidEmail(currentEmail))
    {
        return "Jy moet ingeteken wees om jou e-posadres te verander.";
    }

    if (string.IsNullOrWhiteSpace(request.NewEmail) ||
        request.NewEmail.Length > 254 ||
        !IsValidEmail(request.NewEmail))
    {
        return "Gebruik asseblief 'n geldige nuwe e-posadres.";
    }

    if (string.Equals(
            currentEmail.Trim(),
            request.NewEmail.Trim(),
            StringComparison.OrdinalIgnoreCase))
    {
        return "Gebruik asseblief 'n nuwe e-posadres wat verskil van jou huidige een.";
    }

    if (string.IsNullOrWhiteSpace(request.CurrentPassword) || request.CurrentPassword.Length is < 6 or > 200)
    {
        return "Vul asseblief jou huidige wagwoord in.";
    }

    return null;
}

static string? ValidateEmailChangeCompletion(AuthEmailChangeCompleteApiRequest request)
{
    if (string.IsNullOrWhiteSpace(request.AccessToken) || string.IsNullOrWhiteSpace(request.RefreshToken))
    {
        return "Die bevestiging-skakel is ongeldig of het verval. Probeer asseblief weer.";
    }

    if (string.IsNullOrWhiteSpace(request.EmailChangeState))
    {
        return "Die bevestiging-skakel is ongeldig of onvolledig. Probeer asseblief weer.";
    }

    return null;
}

static bool TryReadEmailChangeCallbackState(
    string protectedValue,
    IDataProtector protector,
    out EmailChangeCallbackStatePayload? payload)
{
    payload = null;
    if (string.IsNullOrWhiteSpace(protectedValue))
    {
        return false;
    }

    try
    {
        var json = protector.Unprotect(protectedValue);
        payload = JsonSerializer.Deserialize<EmailChangeCallbackStatePayload>(json);
        return payload is not null &&
               !string.IsNullOrWhiteSpace(payload.CurrentEmail) &&
               !string.IsNullOrWhiteSpace(payload.NewEmail);
    }
    catch
    {
        return false;
    }
}

static IReadOnlyList<SearchSiteCandidate> BuildSearchStaticCandidates() =>
[
    new(
        Title: "Tuis",
        Description: "Schink Stories tuisblad met gratis stories, nuutste stories en kontak.",
        Url: "/",
        Kind: "Bladsy",
        Keywords: "tuis huis kontak planne afrikaans oudiostories",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Blog",
        Description: "Lees die jongste blog plasings, wenke en nuus van Schink Stories.",
        Url: "/blog",
        Kind: "Bladsy",
        Keywords: "blog artikels nuus wenke afrikaans",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Gratis stories",
        Description: "Drie gratis Afrikaanse stories vir jou gesin.",
        Url: "/luister",
        Kind: "Bladsy",
        Keywords: "gratis luister probeer stories",
        ThumbnailPath: "/stories/Schink_Stories_Gratis_Blad_Banner.webp",
        IsSitePage: true),
    new(
        Title: "Hulpbronne",
        Description: "Laai Schink Stories aktiwiteite en storiekaarte af.",
        Url: "/resources",
        Kind: "Bladsy",
        Keywords: "hulpbronne aktiwiteite storiekaarte pdf aflaai",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Alle stories",
        Description: "Volledige versameling stories op Schink Stories.",
        Url: "/luister",
        Kind: "Bladsy",
        Keywords: "alle stories intekening luister",
        ThumbnailPath: "/branding/DIS_STORIETYD.png",
        IsSitePage: true),
    new(
        Title: "My stories",
        Description: "Jou persoonlike lys van stories wat jy reeds geluister het of nog besig is.",
        Url: "/my-stories",
        Kind: "Bladsy",
        Keywords: "my stories geluister vordering voortgaan",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Meer oor Ons",
        Description: "Lees oor Schink Stories se missie, visie, waardes en belofte.",
        Url: "/meer-oor-ons",
        Kind: "Bladsy",
        Keywords: "wie ons is missie visie waardes belofte ouers",
        ThumbnailPath: "/branding/Schink_Die_Ware_Wenner_Schink_Stories_600x600.png",
        IsSitePage: true),
    new(
        Title: "Karakters",
        Description: "Ontsluit Schink Stories karakters deur na hul stories te luister.",
        Url: "/karakters",
        Kind: "Bladsy",
        Keywords: "karakters ontsluit misterie luister profiel",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Intekening en betaling",
        Description: "Bestuur jou Schink Stories intekening en betaalopsies.",
        Url: "/intekening-en-betaling",
        Kind: "Bladsy",
        Keywords: "intekening betaling planne opsies rekening",
        ThumbnailPath: StoryItem.PlaceholderImagePath,
        IsSitePage: true),
    new(
        Title: "Opsies",
        Description: "Vergelyk planne en kies die beste opsie vir jou gesin.",
        Url: "/opsies",
        Kind: "Bladsy",
        Keywords: "pryse planne betaal intekening",
        ThumbnailPath: "/branding/Schink_Stories_Home_Banner_White.png",
        IsSitePage: true),
    new(
        Title: "Teken in",
        Description: "Teken in op jou Schink Stories rekening.",
        Url: "/teken-in",
        Kind: "Bladsy",
        Keywords: "login rekening registreer",
        ThumbnailPath: "/branding/schink-logo-text.png",
        IsSitePage: true),
    new(
        Title: "Teken op",
        Description: "Skep jou Schink Stories rekening.",
        Url: "/teken-op",
        Kind: "Bladsy",
        Keywords: "signup registreer skep rekening",
        ThumbnailPath: "/branding/schink-logo-text.png",
        IsSitePage: true)
];

static IReadOnlyList<SearchSiteResult> SearchSiteCandidates(IEnumerable<SearchSiteCandidate> candidates, string query)
{
    var normalizedQuery = NormalizeForSearch(query);
    if (string.IsNullOrWhiteSpace(normalizedQuery))
    {
        return Array.Empty<SearchSiteResult>();
    }

    var queryTerms = normalizedQuery
        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal)
        .ToArray();
    if (queryTerms.Length == 0)
    {
        return Array.Empty<SearchSiteResult>();
    }

    var results = new List<SearchSiteResult>();
    foreach (var candidate in candidates)
    {
        var normalizedTitle = NormalizeForSearch(candidate.Title);
        var normalizedBody = NormalizeForSearch($"{candidate.Description} {candidate.Keywords}");
        var normalizedContent = $"{normalizedTitle} {normalizedBody}";
        if (!queryTerms.All(term => normalizedContent.Contains(term, StringComparison.Ordinal)))
        {
            continue;
        }

        var score = 0;
        if (normalizedTitle.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 140;
        }

        if (normalizedBody.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 70;
        }

        foreach (var term in queryTerms)
        {
            if (normalizedTitle.Contains(term, StringComparison.Ordinal))
            {
                score += 24;
            }

            if (normalizedBody.Contains(term, StringComparison.Ordinal))
            {
                score += 10;
            }
        }

        if (candidate.IsSitePage)
        {
            score += 4;
        }

        results.Add(new SearchSiteResult(
            Title: candidate.Title,
            Description: candidate.Description,
            Url: candidate.Url,
            Kind: candidate.Kind,
            ThumbnailPath: candidate.ThumbnailPath,
            Score: score));
    }

    return results
        .OrderByDescending(result => result.Score)
        .ThenBy(result => result.Title, StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

static string BuildBlogSearchKeywords(BlogPostListItem post)
{
    var tags = post.Tags.Count == 0
        ? string.Empty
        : string.Join(' ', post.Tags.Select(tag => tag.Name));

    var content = post.PlainTextContent.Length <= 1200
        ? post.PlainTextContent
        : post.PlainTextContent[..1200];

    return $"{post.Summary} {post.Category?.Name} {tags} blog artikel {content}".Trim();
}

static string BuildBlogRssDocument(HttpRequest request, IReadOnlyList<BlogPostListItem> posts)
{
    var blogUrl = BuildRequestAbsoluteUrl(request, "/blog");
    var items = posts
        .OrderByDescending(post => post.PublishedAt)
        .Take(50)
        .Select(post =>
        {
            var postUrl = BuildRequestAbsoluteUrl(request, $"/blog/{Uri.EscapeDataString(post.Slug)}");
            var item = new XElement("item",
                new XElement("title", post.Title),
                new XElement("link", postUrl),
                new XElement("guid", postUrl),
                new XElement("description", post.Summary),
                new XElement("pubDate", post.PublishedAt.UtcDateTime.ToString("r", CultureInfo.InvariantCulture)));

            if (!string.IsNullOrWhiteSpace(post.AuthorName))
            {
                item.Add(new XElement("author", post.AuthorName));
            }

            if (post.Category is not null)
            {
                item.Add(new XElement("category", post.Category.Name));
            }

            foreach (var tag in post.Tags)
            {
                item.Add(new XElement("category", tag.Name));
            }

            return item;
        })
        .ToArray();

    var lastBuildDate = posts.Count == 0
        ? DateTimeOffset.UtcNow
        : posts.Max(post => post.UpdatedAt > post.PublishedAt ? post.UpdatedAt : post.PublishedAt);

    var document = new XDocument(
        new XDeclaration("1.0", "utf-8", "yes"),
        new XElement("rss",
            new XAttribute("version", "2.0"),
            new XElement("channel",
                new XElement("title", "Schink Stories Blog"),
                new XElement("link", blogUrl),
                new XElement("description", "Afrikaanse stories, wenke en nuus van Schink Stories."),
                new XElement("language", "af-ZA"),
                new XElement("lastBuildDate", lastBuildDate.UtcDateTime.ToString("r", CultureInfo.InvariantCulture)),
                items)));

    return document.ToString(SaveOptions.DisableFormatting);
}

static string NormalizeForSearch(string value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return string.Empty;
    }

    var normalized = value.Normalize(NormalizationForm.FormD);
    var builder = new StringBuilder(normalized.Length);

    foreach (var character in normalized)
    {
        if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
        {
            builder.Append(char.ToLowerInvariant(character));
        }
    }

    return builder.ToString().Normalize(NormalizationForm.FormC);
}

static Dictionary<string, string[]> ValidateContactRequest(ContactApiRequest request)
{
    var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 120)
    {
        errors["name"] = ["Vul asseblief jou naam in."];
    }

    if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 254 || !IsValidEmail(request.Email))
    {
        errors["email"] = ["Gebruik asseblief 'n geldige e-posadres."];
    }

    if (string.IsNullOrWhiteSpace(request.Subject) || request.Subject.Length > 140)
    {
        errors["subject"] = ["Vul asseblief 'n onderwerp in."];
    }

    if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 4000)
    {
        errors["message"] = ["Vul asseblief jou boodskap in."];
    }

    return errors;
}

static IReadOnlyList<WinkelAddressSuggestion> MapGeoapifyAddressSuggestions(JsonElement root)
{
    if (!root.TryGetProperty("results", out var resultsElement) ||
        resultsElement.ValueKind != JsonValueKind.Array)
    {
        return Array.Empty<WinkelAddressSuggestion>();
    }

    var suggestions = new List<WinkelAddressSuggestion>();
    var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var resultElement in resultsElement.EnumerateArray())
    {
        if (resultElement.ValueKind != JsonValueKind.Object)
        {
            continue;
        }

        var label = ReadJsonString(resultElement, "formatted");
        var addressLine1 = ReadJsonString(resultElement, "address_line1");
        if (string.IsNullOrWhiteSpace(addressLine1))
        {
            addressLine1 = BuildStreetAddressLine(
                ReadJsonString(resultElement, "housenumber"),
                ReadJsonString(resultElement, "street"),
                ReadJsonString(resultElement, "name"));
        }

        var city = FirstNonEmpty(
            ReadJsonString(resultElement, "city"),
            ReadJsonString(resultElement, "town"),
            ReadJsonString(resultElement, "village"),
            ReadJsonString(resultElement, "municipality"),
            ReadJsonString(resultElement, "county"));
        var suburb = FirstNonEmpty(
            ReadJsonString(resultElement, "suburb"),
            ReadJsonString(resultElement, "district"),
            ReadJsonString(resultElement, "city_district"),
            ReadJsonString(resultElement, "neighbourhood"),
            ReadJsonString(resultElement, "quarter"));
        var postalCode = ReadJsonString(resultElement, "postcode");

        if (string.IsNullOrWhiteSpace(label))
        {
            label = string.Join(", ", new[] { addressLine1, suburb, city, postalCode }
                .Where(static value => !string.IsNullOrWhiteSpace(value)));
        }

        if (string.IsNullOrWhiteSpace(label) ||
            !seenLabels.Add(label))
        {
            continue;
        }

        suggestions.Add(new WinkelAddressSuggestion(
            Label: label,
            AddressLine1: addressLine1,
            AddressLine2: null,
            Suburb: suburb,
            City: city,
            PostalCode: postalCode));
    }

    return suggestions;
}

static string? ReadJsonString(JsonElement element, string propertyName)
{
    if (!element.TryGetProperty(propertyName, out var propertyElement) ||
        propertyElement.ValueKind != JsonValueKind.String)
    {
        return null;
    }

    var value = propertyElement.GetString()?.Trim();
    return string.IsNullOrWhiteSpace(value) ? null : value;
}

static string? BuildStreetAddressLine(string? houseNumber, string? street, string? name)
{
    if (!string.IsNullOrWhiteSpace(street))
    {
        return string.IsNullOrWhiteSpace(houseNumber)
            ? street
            : $"{houseNumber} {street}";
    }

    return string.IsNullOrWhiteSpace(name) ? null : name;
}

static string? FirstNonEmpty(params string?[] values) =>
    values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));

static bool IsValidEmail(string value)
{
    try
    {
        _ = new MailAddress(value);
        return true;
    }
    catch
    {
        return false;
    }
}

static bool IsValidMobileNumber(string value)
{
    var sanitized = value.Replace(" ", string.Empty)
        .Replace("-", string.Empty)
        .Replace("(", string.Empty)
        .Replace(")", string.Empty);

    return Regex.IsMatch(sanitized, @"^\+?[0-9]{7,20}$", RegexOptions.CultureInvariant);
}

static string? TrimOrNull(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Trim();

static string? GetSignedInEmail(ClaimsPrincipal user) =>
    user.Identity?.IsAuthenticated == true
        ? user.FindFirst(ClaimTypes.Email)?.Value ?? user.Identity?.Name
        : null;

static async Task<MobileSessionResponse> BuildMobileSessionResponseAsync(
    HttpContext httpContext,
    ISubscriptionLedgerService subscriptionLedgerService,
    IStoryFavoriteService storyFavoriteService)
{
    var signedInEmail = GetSignedInEmail(httpContext.User);
    var isSignedIn = !string.IsNullOrWhiteSpace(signedInEmail);
    var hasPaidSubscription = isSignedIn &&
        await subscriptionLedgerService.HasActivePaidSubscriptionAsync(signedInEmail, httpContext.RequestAborted);
    var activeTierCodes = isSignedIn
        ? await subscriptionLedgerService.GetActiveTierCodesAsync(signedInEmail, httpContext.RequestAborted)
        : Array.Empty<string>();
    var hasFullStoryAccess = StoryAccessPolicy.HasAllStoriesAccess(activeTierCodes);
    var favoriteStorySlugs = isSignedIn
        ? await storyFavoriteService.GetFavoriteStorySlugsAsync(signedInEmail, cancellationToken: httpContext.RequestAborted)
        : Array.Empty<string>();
    var subscriberProfile = isSignedIn
        ? await subscriptionLedgerService.GetSubscriberProfileAsync(signedInEmail, httpContext.RequestAborted)
        : null;
    var displayName = ResolveMobileProfileDisplayName(httpContext.User, subscriberProfile, signedInEmail);
    var profileImageUrl = ResolveMobileProfileImageUrl(httpContext, subscriberProfile);

    return new MobileSessionResponse(
        IsSignedIn: isSignedIn,
        Email: signedInEmail,
        DisplayName: displayName,
        ProfileImageUrl: profileImageUrl,
        FirstName: ResolveMobileProfileFirstName(httpContext.User, subscriberProfile),
        LastName: ResolveMobileProfileLastName(httpContext.User, subscriberProfile),
        MobileNumber: ResolveMobileProfileMobileNumber(httpContext.User, subscriberProfile),
        HasPaidSubscription: hasPaidSubscription,
        HasFullStoryAccess: hasFullStoryAccess,
        FavoriteStorySlugs: favoriteStorySlugs,
        LoginUrl: ToAbsoluteUri(httpContext, "/teken-in"),
        SignupUrl: ToAbsoluteUri(httpContext, "/teken-op"),
        PlansUrl: ToAbsoluteUri(httpContext, "/opsies"));
}

static string? ResolveMobileProfileDisplayName(
    ClaimsPrincipal user,
    SubscriberProfile? profile,
    string? signedInEmail)
{
    var displayName = profile?.DisplayName;
    if (string.IsNullOrWhiteSpace(displayName))
    {
        displayName = $"{profile?.FirstName} {profile?.LastName}".Trim();
    }

    if (string.IsNullOrWhiteSpace(displayName))
    {
        displayName = user.FindFirst(ClaimTypes.Name)?.Value
            ?? user.FindFirst(ClaimTypes.GivenName)?.Value
            ?? signedInEmail;
    }

    return string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
}

static string? ResolveMobileProfileFirstName(ClaimsPrincipal user, SubscriberProfile? profile) =>
    TrimOrNull(profile?.FirstName)
    ?? TrimOrNull(user.FindFirst(ClaimTypes.GivenName)?.Value)
    ?? TrimOrNull(user.FindFirst("first_name")?.Value);

static string? ResolveMobileProfileLastName(ClaimsPrincipal user, SubscriberProfile? profile) =>
    TrimOrNull(profile?.LastName)
    ?? TrimOrNull(user.FindFirst(ClaimTypes.Surname)?.Value)
    ?? TrimOrNull(user.FindFirst("last_name")?.Value);

static string? ResolveMobileProfileMobileNumber(ClaimsPrincipal user, SubscriberProfile? profile) =>
    TrimOrNull(profile?.MobileNumber)
    ?? TrimOrNull(user.FindFirst("mobile_number")?.Value)
    ?? TrimOrNull(user.FindFirst("phone_number")?.Value);

static string? ResolveMobileProfileImageUrl(HttpContext httpContext, SubscriberProfile? profile)
{
    var profileImageUrl = profile?.ProfileImageUrl;
    if (string.IsNullOrWhiteSpace(profileImageUrl))
    {
        profileImageUrl = httpContext.User.FindFirst("picture")?.Value
            ?? httpContext.User.FindFirst("avatar_url")?.Value
            ?? httpContext.User.FindFirst("profile_image_url")?.Value
            ?? httpContext.User.FindFirst("photo_url")?.Value;
    }

    if (string.IsNullOrWhiteSpace(profileImageUrl))
    {
        return null;
    }

    var trimmed = profileImageUrl.Trim();
    if (trimmed.StartsWith("/", StringComparison.Ordinal))
    {
        return ToAbsoluteUri(httpContext, trimmed);
    }

    return Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) &&
           (string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        ? parsed.ToString()
        : null;
}

static async Task<MobileStoryAccess> ResolveMobileStoryAccessAsync(
    HttpContext httpContext,
    ISubscriptionLedgerService subscriptionLedgerService)
{
    var signedInEmail = GetSignedInEmail(httpContext.User);
    if (string.IsNullOrWhiteSpace(signedInEmail))
    {
        return new MobileStoryAccess(false, false);
    }

    var paidTask = subscriptionLedgerService.HasActivePaidSubscriptionAsync(
        signedInEmail,
        httpContext.RequestAborted);
    var activeTierCodesTask = subscriptionLedgerService.GetActiveTierCodesAsync(
        signedInEmail,
        httpContext.RequestAborted);
    await Task.WhenAll(paidTask, activeTierCodesTask);

    return new MobileStoryAccess(
        IsAuthenticated: true,
        HasPaidSubscription: paidTask.Result,
        ActiveTierCodes: activeTierCodesTask.Result);
}

static string ToAbsoluteUri(HttpContext httpContext, string? pathOrUrl)
{
    if (string.IsNullOrWhiteSpace(pathOrUrl))
    {
        return string.Empty;
    }

    var trimmedPathOrUrl = pathOrUrl.Trim();
    if (trimmedPathOrUrl.StartsWith("//", StringComparison.Ordinal))
    {
        trimmedPathOrUrl = $"https:{trimmedPathOrUrl}";
    }

    if (Uri.TryCreate(trimmedPathOrUrl, UriKind.Absolute, out var absoluteUri) &&
        absoluteUri.Scheme is "http" or "https")
    {
        return absoluteUri.ToString();
    }

    var request = httpContext.Request;
    var forwardedProto = request.Headers["X-Forwarded-Proto"].FirstOrDefault();
    var forwardedHost = request.Headers["X-Forwarded-Host"].FirstOrDefault();

    var scheme = !string.IsNullOrWhiteSpace(forwardedProto)
        ? forwardedProto.Split(',')[0].Trim()
        : request.Scheme;
    if (string.IsNullOrWhiteSpace(scheme) || string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase))
    {
        scheme = "https";
    }

    var host = !string.IsNullOrWhiteSpace(forwardedHost)
        ? forwardedHost.Split(',')[0].Trim()
        : request.Host.Value;
    if (string.IsNullOrWhiteSpace(host))
    {
        host = "www.schink.co.za";
    }

    var baseUrl = $"{scheme}://{host}{request.PathBase}".TrimEnd('/');
    return $"{baseUrl}/{trimmedPathOrUrl.TrimStart('/')}";
}

static string ToMobileMediaUri(HttpContext httpContext, string? pathOrUrl)
{
    if (string.IsNullOrWhiteSpace(pathOrUrl))
    {
        return string.Empty;
    }

    var trimmedPathOrUrl = pathOrUrl.Trim();
    if (trimmedPathOrUrl.StartsWith("//", StringComparison.Ordinal))
    {
        trimmedPathOrUrl = $"https:{trimmedPathOrUrl}";
    }

    if (TryExtractImageProxySource(trimmedPathOrUrl, out var proxiedSourceUrl))
    {
        return proxiedSourceUrl;
    }

    if (Uri.TryCreate(trimmedPathOrUrl, UriKind.Absolute, out var absoluteUri) &&
        absoluteUri.Scheme is "http" or "https")
    {
        return absoluteUri.ToString();
    }

    return ToAbsoluteUri(httpContext, trimmedPathOrUrl);
}

static MobilePlaylistResponse BuildMobilePlaylistResponse(HttpContext httpContext, StoryPlaylist playlist,
    MobileStoryAccess access, IReadOnlySet<string> favoriteSet)
{
    MobileStorySummaryResponse MapStory(StoryItem story) =>
        BuildMobileStorySummary(
            httpContext,
            story,
            source: "luister",
            isLocked: !access.CanPlay(story),
            isFavorite: favoriteSet.Contains(story.Slug));

    return new(
        Slug: playlist.Slug,
        Title: playlist.Title,
        Description: playlist.Description,
        ArtworkUrl: BuildMobilePlaylistArtworkUri(httpContext, playlist),
        BackdropUrl: BuildMobilePlaylistBackdropUri(httpContext, playlist),
        Stories: playlist.Stories.Select(MapStory).ToArray(),
        ShowShowcaseImageOnLuisterPage: playlist.ShowShowcaseImageOnLuisterPage,
        ShowcaseStory: playlist.PreferredStory is null ? null : MapStory(playlist.PreferredStory),
        LogoUrl: BuildMobilePlaylistLogoUri(httpContext, playlist),
        BackgroundStartColorHex: playlist.AccentColorHex,
        BackgroundEndColorHex: playlist.AccentColorEndHex ?? playlist.AccentColorHex,
        FontColorHex: playlist.FontColorHex);
}

static string[] BuildPersonalCoverUrls(HttpContext httpContext, StoryPlaylist playlist) =>
    playlist.CoverPaths.Select(path => ToMobileMediaUri(httpContext, path)).ToArray();

static string BuildMobilePlaylistArtworkUri(HttpContext httpContext, StoryPlaylist playlist)
{
    var candidates = new[]
    {
        playlist.ShowcaseImagePath,
        playlist.PreferredStory?.ImagePath,
        playlist.PreferredStory?.ThumbnailPath,
        playlist.BackdropImagePath,
        playlist.LogoImagePath,
        "/branding/Schink_Stories_01.png"
    };

    foreach (var candidate in candidates)
    {
        var normalized = NormalizeMobilePlaylistImagePath(candidate);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return ToMobileMediaUri(httpContext, normalized);
        }
    }

    return ToMobileMediaUri(httpContext, "/branding/Schink_Stories_01.png");
}

static string BuildMobilePlaylistBackdropUri(HttpContext httpContext, StoryPlaylist playlist)
{
    var configuredBackdrop = NormalizeMobilePlaylistImagePath(playlist.BackdropImagePath);
    if (!string.IsNullOrWhiteSpace(configuredBackdrop))
    {
        return ToMobileMediaUri(httpContext, configuredBackdrop);
    }

    var configuredLogo = NormalizeMobilePlaylistImagePath(playlist.LogoImagePath);
    var fallback = !string.IsNullOrWhiteSpace(configuredLogo)
        ? StoryPlaylist.DefaultBackdropImagePath
        : playlist.Stories.FirstOrDefault()?.ImagePath ?? StoryPlaylist.DefaultBackdropImagePath;
    return ToMobileMediaUri(httpContext, NormalizeMobilePlaylistImagePath(fallback) ?? StoryPlaylist.DefaultBackdropImagePath);
}

static string? BuildMobilePlaylistLogoUri(HttpContext httpContext, StoryPlaylist playlist)
{
    var configuredLogo = NormalizeMobilePlaylistImagePath(playlist.LogoImagePath);
    return string.IsNullOrWhiteSpace(configuredLogo)
        ? null
        : ToMobileMediaUri(httpContext, configuredLogo);
}

static string? NormalizeMobilePlaylistImagePath(string? value) =>
    string.IsNullOrWhiteSpace(value)
        ? null
        : StoryItem.RewriteImagePathForBrowser(value.Trim());

static bool IsMobileSpeellysteSystemPlaylist(StoryPlaylist playlist) =>
    string.Equals(playlist.SystemKey, "speellyste", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(playlist.Slug, "speellyste", StringComparison.OrdinalIgnoreCase);

static bool TryExtractImageProxySource(string pathOrUrl, out string sourceUrl)
{
    sourceUrl = string.Empty;
    var queryStart = pathOrUrl.IndexOf('?', StringComparison.Ordinal);
    var path = queryStart >= 0 ? pathOrUrl[..queryStart] : pathOrUrl;
    if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var absoluteUri) &&
        absoluteUri.Scheme is "http" or "https")
    {
        path = absoluteUri.AbsolutePath;
        queryStart = absoluteUri.Query.Length > 0 ? 0 : -1;
    }

    if (!string.Equals(path.TrimEnd('/'), "/media/image", StringComparison.OrdinalIgnoreCase) ||
        queryStart < 0)
    {
        return false;
    }

    var query = Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var queryUri)
        ? queryUri.Query
        : pathOrUrl[queryStart..];
    var values = QueryHelpers.ParseQuery(query);
    if (!values.TryGetValue("src", out var sourceValues))
    {
        return false;
    }

    var candidate = sourceValues.FirstOrDefault();
    if (string.IsNullOrWhiteSpace(candidate) ||
        !Uri.TryCreate(candidate, UriKind.Absolute, out var sourceUri) ||
        sourceUri.Scheme is not ("http" or "https"))
    {
        return false;
    }

    sourceUrl = sourceUri.ToString();
    return true;
}

static async Task<string?> ResolveMobileAudioUrlAsync(
    HttpContext httpContext,
    StoryItem story,
    IAudioAccessService audioAccessService,
    IStoryMediaStorageService storyMediaStorageService,
    bool allowsGuestPlayback)
{
    if (string.Equals(story.AudioProvider, "r2", StringComparison.OrdinalIgnoreCase))
    {
        var readUri = await storyMediaStorageService.CreateAudioReadUrlAsync(
            story.AudioBucket,
            story.AudioFileName,
            TimeSpan.FromHours(4),
            httpContext.RequestAborted);
        return readUri?.ToString();
    }

    return ToAbsoluteUri(httpContext, audioAccessService.CreateSignedAudioUrl(story.Slug, allowsGuestPlayback: allowsGuestPlayback));
}

static MobileStorySummaryResponse BuildMobileStorySummary(
    HttpContext httpContext,
    StoryItem story,
    string source,
    bool isLocked,
    bool isFavorite) =>
    new(
        Slug: story.Slug,
        Title: story.Title,
        Description: story.Description,
        ImageUrl: ToMobileMediaUri(httpContext, story.ImagePath),
        ThumbnailUrl: ToMobileMediaUri(httpContext, story.ThumbnailPath),
        Source: source,
        IsLocked: isLocked,
        IsFavorite: isFavorite,
        DetailUrl: ToAbsoluteUri(
            httpContext,
            $"/luister/{Uri.EscapeDataString(story.Slug)}"),
        DurationSeconds: story.DurationSeconds,
        StoryType: story.StoryType,
        RequiresFullStoryAccess: StoryAccessPolicy.ResolveRequirement(source, story) == StoryAccessRequirement.AllStoriesOnly);

static async Task<IReadOnlyList<MobileStoryCharacterResponse>> BuildMobileStoryCharacterTilesAsync(
    HttpContext httpContext,
    StoryItem story,
    string? signedInEmail,
    ICharacterCatalogService characterCatalogService,
    ICharacterTrackingService characterTrackingService,
    IStoryTrackingService storyTrackingService)
{
    if (story.Characters is not { Count: > 0 })
    {
        return Array.Empty<MobileStoryCharacterResponse>();
    }

    try
    {
        var publishedCharacters = await characterCatalogService.GetPublishedCharactersAsync(httpContext.RequestAborted);
        var unlockProgress = await LoadMobileCharacterUnlockProgressAsync(
            signedInEmail,
            characterTrackingService,
            storyTrackingService,
            httpContext.RequestAborted);
        var unlockStates = CharacterUnlockEvaluator.EvaluateUnlockStates(
            publishedCharacters,
            unlockProgress.ProgressLookup,
            unlockProgress.ProfileListenLookup);

        return story.Characters
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(characterName => BuildMobileStoryCharacterTile(httpContext, characterName, publishedCharacters, unlockStates))
            .ToArray();
    }
    catch
    {
        return story.Characters
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(characterName => new MobileStoryCharacterResponse(characterName.Trim(), null, null, true))
            .ToArray();
    }
}

static async Task<MobileCharacterUnlockProgress> LoadMobileCharacterUnlockProgressAsync(
    string? email,
    ICharacterTrackingService characterTrackingService,
    IStoryTrackingService storyTrackingService,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(email))
    {
        return MobileCharacterUnlockProgress.Empty;
    }

    var progressTask = storyTrackingService.GetUserStoryProgressAsync(email, cancellationToken);
    var profileListenTask = characterTrackingService.GetUserProfileListenStatsAsync(email, cancellationToken);
    await Task.WhenAll(progressTask, profileListenTask);

    var progressLookup = progressTask.Result
        .GroupBy(progress => progress.StorySlug, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            group => group.Key,
            group => group.OrderByDescending(item => item.LastListenedAtUtc).First(),
            StringComparer.OrdinalIgnoreCase);
    var profileListenLookup = profileListenTask.Result
        .GroupBy(item => item.CharacterSlug, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            group => group.Key,
            group => group.Sum(item => item.ListenCount),
            StringComparer.OrdinalIgnoreCase);

    return new MobileCharacterUnlockProgress(progressLookup, profileListenLookup);
}

static async Task<MobileCharacterUnlockProgress> TryLoadMobileCharacterUnlockProgressAsync(
    string? email,
    ICharacterTrackingService characterTrackingService,
    IStoryTrackingService storyTrackingService,
    CancellationToken cancellationToken)
{
    try
    {
        return await LoadMobileCharacterUnlockProgressAsync(
            email,
            characterTrackingService,
            storyTrackingService,
            cancellationToken);
    }
    catch
    {
        return MobileCharacterUnlockProgress.Empty;
    }
}

static MobileStoryCharacterResponse BuildMobileStoryCharacterTile(
    HttpContext httpContext,
    string characterName,
    IReadOnlyList<StoryCharacterItem> publishedCharacters,
    IReadOnlyDictionary<Guid, bool> unlockStates)
{
    var displayName = characterName.Trim();
    var matchedCharacter = FindMobilePublishedCharacter(displayName, publishedCharacters);

    if (matchedCharacter is null)
    {
        return new MobileStoryCharacterResponse(displayName, null, null, true);
    }

    var isUnlocked = unlockStates.TryGetValue(matchedCharacter.CharacterId, out var unlocked) && unlocked;
    var imagePath = isUnlocked ? matchedCharacter.ImagePath : matchedCharacter.MysteryImagePath;
    var imageUrl = ResolveMobileCharacterImageUrl(httpContext, imagePath, matchedCharacter.UpdatedAt);
    var resolvedDisplayName = isUnlocked ? matchedCharacter.DisplayName : "?????";
    var imageAlt = isUnlocked
        ? $"Illustrasie van {matchedCharacter.DisplayName}"
        : "Mysterie karakter illustrasie";

    return new MobileStoryCharacterResponse(
        resolvedDisplayName,
        imageUrl,
        imageAlt,
        string.IsNullOrWhiteSpace(imageUrl));
}

static IReadOnlyDictionary<string, MobileCharacterStoryLinkResponse> BuildMobileCharacterStoryLookup(
    IReadOnlyList<StoryItem> freeStories,
    IReadOnlyList<StoryItem> luisterStories)
{
    return freeStories
        .Select(story => BuildMobileCharacterStoryLink(story, "gratis"))
        .Concat(luisterStories.Select(story => BuildMobileCharacterStoryLink(story, "luister")))
        .GroupBy(story => story.Slug, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
}

static MobileCharacterStoryLinkResponse BuildMobileCharacterStoryLink(StoryItem story, string source) =>
    new(
        Slug: story.Slug,
        Title: story.Title,
        Source: source,
        ImageUrl: story.ImagePath);

static MobileCharacterCardResponse BuildMobileCharacterCard(
    HttpContext httpContext,
    StoryCharacterItem character,
    IReadOnlyDictionary<string, MobileCharacterStoryLinkResponse> storyLookup,
    IReadOnlyDictionary<Guid, bool> unlockStates,
    int displayOrder,
    IAudioAccessService audioAccessService,
    IWebHostEnvironment environment)
{
    var relatedStories = CharacterUnlockEvaluator.GetRelevantStorySlugs(character)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(slug => storyLookup.TryGetValue(slug, out var story) ? story : null)
        .Where(static story => story is not null)
        .Cast<MobileCharacterStoryLinkResponse>()
        .Select(story => story with { ImageUrl = ToMobileMediaUri(httpContext, story.ImageUrl) })
        .ToArray();
    var primaryStory = ResolveMobileCharacterPrimaryStory(character, relatedStories);
    var isUnlocked = unlockStates.TryGetValue(character.CharacterId, out var unlocked) && unlocked;
    var hasStoryDrivenUnlockRule = CharacterUnlockEvaluator.HasStoryDrivenUnlockRule(character);
    var imagePath = isUnlocked ? character.ImagePath : character.MysteryImagePath;
    var summaryText = isUnlocked
        ? character.Tagline ?? "Hierdie karakter se profiel is nou oop."
        : hasStoryDrivenUnlockRule
            ? "Luister volgens die reël om oop te sluit."
            : "Hou aan luister en verken om oop te sluit.";
    var callToActionLabel = isUnlocked
        ? "Luister weer na storie"
        : primaryStory is null
            ? string.Empty
            : hasStoryDrivenUnlockRule
                ? "Luister en sluit oop"
                : "Luister storie";
    var previewAudioClips = isUnlocked
        ? character.AudioClips
            .OrderBy(clip => clip.SortOrder)
            .ThenBy(clip => clip.Title, StringComparer.OrdinalIgnoreCase)
            .Select(clip => new MobileCharacterAudioClipResponse(
                clip.Title,
                clip.StreamSlug,
                ToAbsoluteUri(httpContext, audioAccessService.CreateSignedAudioUrl(clip.StreamSlug, TimeSpan.FromHours(2)))))
            .ToArray()
        : Array.Empty<MobileCharacterAudioClipResponse>();

    return new MobileCharacterCardResponse(
        CharacterId: character.CharacterId,
        Slug: character.Slug,
        DisplayName: character.DisplayName,
        Heading: isUnlocked ? character.DisplayName : "?????",
        SummaryText: summaryText,
        ImageUrl: ResolveMobileCharacterImageUrl(httpContext, imagePath, character.UpdatedAt),
        MatchImageUrl: ResolveMobileCharacterImageUrl(httpContext, character.ImagePath, character.UpdatedAt),
        MysteryImageUrl: string.IsNullOrWhiteSpace(character.MysteryImagePath)
            ? null
            : ResolveMobileCharacterImageUrl(httpContext, character.MysteryImagePath, character.UpdatedAt),
        ImageAlt: isUnlocked
            ? $"Illustrasie van {character.DisplayName}"
            : $"Mysterie illustrasie vir {character.DisplayName}",
        IsUnlocked: isUnlocked,
        DisplayOrder: displayOrder,
        Tagline: isUnlocked ? character.Tagline : null,
        Species: isUnlocked ? character.Species : null,
        Habitat: isUnlocked ? character.Habitat : null,
        Catchphrase: isUnlocked ? character.Catchphrase : null,
        FavoriteThing: isUnlocked ? character.FavoriteThing : null,
        CharacterTrait: isUnlocked ? character.CharacterTrait : null,
        GoldenLesson: isUnlocked ? character.GoldenLesson : null,
        CoreValue: isUnlocked ? character.CoreValue : null,
        FirstAppearance: isUnlocked ? character.FirstAppearance : null,
        Friends: isUnlocked ? character.Friends : null,
        ReflectionQuestion: isUnlocked ? character.ReflectionQuestion : null,
        ChallengeText: isUnlocked ? character.ChallengeText : null,
        PreviewAudioClips: previewAudioClips,
        PrimaryStory: primaryStory,
        RelatedStories: relatedStories,
        CallToActionLabel: callToActionLabel,
        PreviewImageUrl: ResolveMobileCharacterPreviewImageUrl(
            httpContext,
            environment,
            imagePath,
            character.UpdatedAt),
        MatchPreviewImageUrl: ResolveMobileCharacterPreviewImageUrl(
            httpContext,
            environment,
            character.ImagePath,
            character.UpdatedAt),
        MysteryPreviewImageUrl: ResolveMobileCharacterPreviewImageUrl(
            httpContext,
            environment,
            character.MysteryImagePath,
            character.UpdatedAt));
}

static MobileCharacterStoryLinkResponse? ResolveMobileCharacterPrimaryStory(
    StoryCharacterItem character,
    IReadOnlyList<MobileCharacterStoryLinkResponse> relatedStories)
{
    if (!string.IsNullOrWhiteSpace(character.UnlockStorySlug))
    {
        var unlockStory = relatedStories.FirstOrDefault(story =>
            string.Equals(story.Slug, character.UnlockStorySlug, StringComparison.OrdinalIgnoreCase));
        if (unlockStory is not null)
        {
            return unlockStory;
        }
    }

    return relatedStories.FirstOrDefault();
}

static StoryCharacterItem? FindMobilePublishedCharacter(
    string characterName,
    IReadOnlyList<StoryCharacterItem> publishedCharacters)
{
    var normalizedName = NormalizeMobileCharacterToken(characterName);
    return publishedCharacters.FirstOrDefault(character =>
        string.Equals(NormalizeMobileCharacterToken(character.DisplayName), normalizedName, StringComparison.Ordinal) ||
        string.Equals(NormalizeMobileCharacterToken(character.Slug.Replace("-", " ")), normalizedName, StringComparison.Ordinal));
}

static string NormalizeMobileCharacterToken(string value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return string.Empty;
    }

    return new string(value
        .Trim()
        .ToLowerInvariant()
        .Where(char.IsLetterOrDigit)
        .ToArray());
}

static string ResolveMobileCharacterImageUrl(
    HttpContext httpContext,
    string? path,
    DateTimeOffset? updatedAt)
{
    var resolvedPath = string.IsNullOrWhiteSpace(path)
        ? StoryItem.PlaceholderImagePath
        : StoryItem.RewriteImagePathForBrowser(path.Trim());
    var imageUrl = ToMobileMediaUri(httpContext, resolvedPath);
    if (updatedAt is null || string.IsNullOrWhiteSpace(imageUrl))
    {
        return imageUrl;
    }

    var separator = imageUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
    return $"{imageUrl}{separator}v={updatedAt.Value.ToUnixTimeSeconds()}";
}

static string? ResolveMobileCharacterPreviewImageUrl(
    HttpContext httpContext,
    IWebHostEnvironment environment,
    string? path,
    DateTimeOffset? updatedAt)
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return null;
    }

    var browserPath = StoryItem.RewriteImagePathForBrowser(path.Trim());
    var requestPath = Uri.TryCreate(browserPath, UriKind.Absolute, out var absoluteUri)
        ? absoluteUri.AbsolutePath
        : browserPath.Split('?', '#')[0];
    if (!requestPath.StartsWith("/branding/characters/", StringComparison.OrdinalIgnoreCase) ||
        requestPath.StartsWith("/branding/characters/thumbs/", StringComparison.OrdinalIgnoreCase))
    {
        return null;
    }

    var fileName = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(requestPath));
    if (string.IsNullOrWhiteSpace(fileName))
    {
        return null;
    }

    var previewPath = $"/branding/characters/thumbs/{Uri.EscapeDataString(fileName)}.webp";
    var physicalPath = Path.Combine(
        environment.WebRootPath,
        "branding",
        "characters",
        "thumbs",
        $"{fileName}.webp");
    return File.Exists(physicalPath)
        ? ResolveMobileCharacterImageUrl(httpContext, previewPath, updatedAt)
        : null;
}

sealed record ContactApiRequest(string? Name, string? Email, string? Subject, string? Message, string? Website);
sealed record AuthSignInApiRequest(string? Email, string? Password);
sealed record AuthPasswordResetRequestApiRequest(string? Email, string? ReturnUrl);
sealed record AuthPasswordResetCompleteApiRequest(string? AccessToken, string? RefreshToken, string? Password);
sealed record AuthPasswordChangeApiRequest(string? CurrentPassword, string? NewPassword);
sealed record AuthEmailChangeRequestApiRequest(string? NewEmail, string? CurrentPassword);
sealed record AuthEmailChangeCompleteApiRequest(string? AccessToken, string? RefreshToken, string? EmailChangeState);
sealed record EmailChangeCallbackStatePayload(DateTimeOffset ExpiresAtUtc, string CurrentEmail, string NewEmail);
sealed record AuthSignUpApiRequest(
    string? FirstName,
    string? LastName,
    string? DisplayName,
    string? Email,
    string? MobileNumber,
    string? Password,
    string? SelectedTierCode,
    string? DiscountCode,
    bool MarketingConsent,
    string? ReferralCode = null,
    string? ReturnUrl = null);
sealed record SignupDiscountPreviewApiRequest(string? DiscountCode, string? SelectedTierCode);
sealed record StoryViewTrackApiRequest(string? StoryPath, string? Source, string? ReferrerPath);
sealed record MobileCharacterListenRequest(string? StreamSlug);
sealed record StoryListenTrackApiRequest(
    string? StoryPath,
    string? Source,
    string? SessionId,
    string? EventType,
    decimal? ListenedSeconds,
    decimal? PositionSeconds,
    decimal? DurationSeconds,
    bool? IsCompleted);
sealed record OortjiesClickTrackApiRequest(string? PagePath, string? Side);
sealed record SearchSiteCandidate(
    string Title,
    string Description,
    string Url,
    string Kind,
    string Keywords,
    string ThumbnailPath,
    bool IsSitePage);
sealed record SearchSiteResult(
    string Title,
    string Description,
    string Url,
    string Kind,
    string ThumbnailPath,
    int Score);
sealed record WinkelAddressAutocompleteResponse(string Query, IReadOnlyList<WinkelAddressSuggestion> Results);
sealed record WinkelAddressSuggestion(
    string Label,
    string? AddressLine1,
    string? AddressLine2,
    string? Suburb,
    string? City,
    string? PostalCode);
sealed record MobilePersonalPlaylistRequest(Guid? PlaylistId, string? Title, IReadOnlyList<string>? StorySlugs, string? ExpectedRevision = null);
sealed record MobileFavoriteMutationRequest(bool IsFavorite, string? Source, string? PlaylistSlug);
sealed record MobileGoogleAuthCompleteRequest(string? Token, bool MarketingConsent = false);
sealed record MobileGoogleAuthCompleteResponse(string Message, MobileSessionResponse Session, bool RequiresAvatarSelection = false);
sealed record MobileAppleAuthCompleteRequest(
    string? IdentityToken,
    string? Nonce,
    string? FirstName,
    string? LastName,
    string? DisplayName,
    bool MarketingConsent = false);
sealed record MobileAppleAuthCompleteResponse(string Message, MobileSessionResponse Session, bool RequiresAvatarSelection = false);
sealed record MobileGoogleAuthTokenPayload(
    DateTimeOffset ExpiresAtUtc, string Email, bool IsNewGratisAccount = false,
    string? FirstName = null, string? LastName = null, bool RequiresAvatarSelection = false);
sealed record MobileProfileUpdateRequest(string? FirstName, string? LastName, string? DisplayName, string? MobileNumber);
sealed record MobileProfileUpdateResponse(string Message, MobileSessionResponse Session);
sealed record MobileAccountDeletionRequest(string? Confirmation);
sealed record MobileAccountDeletionResponse(string Message);
sealed record MobileSessionResponse(
    bool IsSignedIn,
    string? Email,
    string? DisplayName,
    string? ProfileImageUrl,
    string? FirstName,
    string? LastName,
    string? MobileNumber,
    bool HasPaidSubscription,
    bool HasFullStoryAccess,
    IReadOnlyList<string> FavoriteStorySlugs,
    string LoginUrl,
    string SignupUrl,
    string PlansUrl,
    bool SupportsProfileAvatars = true);
sealed record MobilePlansResponse(IReadOnlyList<MobilePlanResponse> Plans);
sealed record MobilePlanResponse(
    string ProductId,
    string Slug,
    string Name,
    string Description,
    decimal Amount,
    int BillingPeriodMonths);
sealed record MobileStoryPreview(string Title, string ImageUrl, string DetailUrl);
sealed record MobileStoryAccess(
    bool IsAuthenticated,
    bool HasPaidSubscription,
    IReadOnlyList<string>? ActiveTierCodes = null)
{
    public bool CanPlay(StoryItem story)
    {
        var requirement = StoryAccessPolicy.ResolveRequirement("luister", story);
        return requirement == StoryAccessRequirement.Free ||
            (IsAuthenticated && StoryAccessPolicy.GetAllowedTierCodes(requirement)
                .Any(tier => ActiveTierCodes?.Contains(tier, StringComparer.OrdinalIgnoreCase) == true));
    }
}
sealed record MobileStorySummaryResponse(
    string Slug,
    string Title,
    string Description,
    string ImageUrl,
    string ThumbnailUrl,
    string Source,
    bool IsLocked,
    bool IsFavorite,
    string DetailUrl,
    decimal? DurationSeconds,
    string StoryType,
    bool RequiresFullStoryAccess = true);
sealed record MobileHomeResponse(
    string HeroTitle,
    string HeroSubtitle,
    string HeroImageUrl,
    string LogoImageUrl,
    IReadOnlyList<MobileStoryPreview> NewestStories,
    IReadOnlyList<MobileStoryPreview> BibleStories,
    IReadOnlyList<MobileStorySummaryResponse> FreeStories);
sealed record MobileStoryCollectionResponse(
    string Title,
    string Description,
    IReadOnlyList<MobileStorySummaryResponse> Stories);
sealed record MobilePlaylistResponse(
    string Slug,
    string Title,
    string? Description,
    string ArtworkUrl,
    string BackdropUrl,
    IReadOnlyList<MobileStorySummaryResponse> Stories,
    bool ShowShowcaseImageOnLuisterPage,
    MobileStorySummaryResponse? ShowcaseStory,
    string? LogoUrl,
    string? BackgroundStartColorHex,
    string? BackgroundEndColorHex,
    string? FontColorHex,
    Guid? PersonalPlaylistId = null,
    IReadOnlyList<string>? CoverUrls = null);
sealed record MobileLuisterResponse(
    bool HasPaidSubscription,
    IReadOnlyList<MobilePlaylistResponse> Playlists,
    IReadOnlyList<MobileLuisterSectionResponse> Sections,
    Guid? FirstGratisVisitId);
sealed record MobileLuisterSectionResponse(
    string Kind,
    string Title,
    int SortOrder,
    MobilePlaylistResponse? Playlist,
    IReadOnlyList<MobilePlaylistResponse> Playlists);
static class MobileLuisterSectionKinds
{
    public const string Playlist = "playlist";
    public const string Speellyste = "speellyste";
}
sealed record MobileCharactersResponse(
    bool IsSignedIn,
    int UnlockedCount,
    int TotalCount,
    IReadOnlyList<MobileCharacterCardResponse> Characters);
sealed record MobileCharacterCardResponse(
    Guid CharacterId,
    string Slug,
    string DisplayName,
    string Heading,
    string SummaryText,
    string ImageUrl,
    string MatchImageUrl,
    string? MysteryImageUrl,
    string ImageAlt,
    bool IsUnlocked,
    int DisplayOrder,
    string? Tagline,
    string? Species,
    string? Habitat,
    string? Catchphrase,
    string? FavoriteThing,
    string? CharacterTrait,
    string? GoldenLesson,
    string? CoreValue,
    string? FirstAppearance,
    string? Friends,
    string? ReflectionQuestion,
    string? ChallengeText,
    IReadOnlyList<MobileCharacterAudioClipResponse> PreviewAudioClips,
    MobileCharacterStoryLinkResponse? PrimaryStory,
    IReadOnlyList<MobileCharacterStoryLinkResponse> RelatedStories,
    string CallToActionLabel,
    string? PreviewImageUrl,
    string? MatchPreviewImageUrl,
    string? MysteryPreviewImageUrl);
sealed record MobileCharacterAudioClipResponse(
    string Title,
    string StreamSlug,
    string AudioUrl);
sealed record MobileCharacterStoryLinkResponse(
    string Slug,
    string Title,
    string Source,
    string ImageUrl);
sealed record MobileStoryDetailResponse(
    MobileStorySummaryResponse Story,
    string? AudioUrl,
    string? VideoUrl,
    string ShareUrl,
    bool RequiresSubscription,
    MobileStorySummaryResponse? PreviousStory,
    MobileStorySummaryResponse? NextStory,
    IReadOnlyList<MobileStorySummaryResponse> RelatedStories,
    string? Summary,
    IReadOnlyList<string> Lessons,
    IReadOnlyList<string> ValueTags,
    IReadOnlyList<string> ConversationQuestions,
    IReadOnlyList<string> Characters,
    IReadOnlyList<MobileStoryCharacterResponse> CharacterTiles,
    string? YouTubeUrl,
    IReadOnlyList<MobileStoryTestQuestionResponse> TestQuestions,
    string LoginUrl,
    string PlansUrl);
sealed record MobileStoryCharacterResponse(
    string DisplayName,
    string? ImageUrl,
    string? ImageAlt,
    bool IsTextOnly);
sealed record MobileStoryTestQuestionResponse(
    string Question,
    string OptionA,
    string OptionB,
    string CorrectOption,
    string? OptionC);
sealed record MobileCharacterUnlockProgress(
    IReadOnlyDictionary<string, UserStoryProgressItem> ProgressLookup,
    IReadOnlyDictionary<string, int> ProfileListenLookup)
{
    public static MobileCharacterUnlockProgress Empty { get; } = new(
        new Dictionary<string, UserStoryProgressItem>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
}
sealed record MobileContentBlockResponse(string Key, string Title, string Body, string ImageUrl);
sealed record MobileAboutResponse(IReadOnlyList<MobileContentBlockResponse> Blocks);
sealed class PublishedStaticAsset;
sealed record AuthCookieSignInResult(bool IsSuccess, string? ErrorMessage = null);
sealed record GooglePkceStateCookiePayload(
    DateTimeOffset ExpiresAtUtc,
    string CodeVerifier,
    string? ReturnUrl,
    bool UseImplicitFlow,
    bool UseMobileCustomSchemeCallback = false,
    string Provider = "google");
