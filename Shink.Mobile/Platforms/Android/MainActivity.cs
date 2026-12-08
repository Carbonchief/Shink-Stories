using Android.App;
using Android.Content.PM;
using Android.OS;
using Microsoft.Maui.Authentication;

namespace Shink.Mobile;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ResizeableActivity = true,
    ConfigurationChanges = ConfigChanges.ScreenSize
        | ConfigChanges.Orientation
        | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Platforms.Android.MobilePushMessagingService.HandleNotificationIntent(Intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        // A standalone browser can return via Back without launching the callback activity.
        // MAUI ignores this once a real callback has already completed the pending request.
        using var returnWithoutCallback = new global::Android.Content.Intent();
        WebAuthenticator.Default.OnResume(returnWithoutCallback);
    }

    protected override void OnNewIntent(global::Android.Content.Intent? intent)
    {
        base.OnNewIntent(intent);
        Platforms.Android.MobilePushMessagingService.HandleNotificationIntent(intent);
    }
}
