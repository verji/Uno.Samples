using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Activity;
using AndroidX.Core.View;

namespace VXChat.Droid;

[Activity(
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    AlwaysRetainTaskState = true,
    ConfigurationChanges = global::Uno.UI.ActivityHelper.AllConfigChanges,
    WindowSoftInputMode = SoftInput.AdjustNothing | SoftInput.StateHidden
)]
public class MainActivity : Microsoft.UI.Xaml.ApplicationActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // Apply system bar insets as padding so content doesn't overlap status/nav bars
        // On Android 15+ (API 35), edge-to-edge is enforced and cannot be disabled
        if (Window?.DecorView is { } decorView)
        {
            ViewCompat.SetOnApplyWindowInsetsListener(decorView, new WindowInsetsListener());
        }

        // Register back navigation handler using OnBackPressedDispatcher (Android 13+ predictive back)
        OnBackPressedDispatcher.AddCallback(this, new VXChatBackCallback(this) { Enabled = true });
    }

    private class WindowInsetsListener : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat OnApplyWindowInsets(Android.Views.View v, WindowInsetsCompat insets)
        {
            var systemBars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            Android.Util.Log.Info("VXChat", $"Window insets: top={systemBars.Top}, bottom={systemBars.Bottom}, left={systemBars.Left}, right={systemBars.Right}");
            v.SetPadding(systemBars.Left, systemBars.Top, systemBars.Right, systemBars.Bottom);
            return WindowInsetsCompat.Consumed;
        }
    }

    private class VXChatBackCallback : OnBackPressedCallback
    {
        private readonly MainActivity _activity;

        public VXChatBackCallback(MainActivity activity) : base(true)
        {
            _activity = activity;
        }

        public override void HandleOnBackPressed()
        {
            Android.Util.Log.Info("VXChat", "HandleOnBackPressed called");

            // Try to let MainPage handle it (in-app navigation)
            var mainPage = MainPage.Current;
            if (mainPage is not null)
            {
                bool handled = false;
                mainPage.DispatcherQueue.TryEnqueue(() =>
                {
                    handled = mainPage.TryGoBack();
                    if (!handled)
                    {
                        Android.Util.Log.Info("VXChat", "Back not handled by MainPage, finishing activity");
                        // Temporarily disable this callback so the system default (finish) runs
                        Enabled = false;
                        _activity.OnBackPressedDispatcher.OnBackPressed();
                        Enabled = true;
                    }
                    else
                    {
                        Android.Util.Log.Info("VXChat", "Back handled by MainPage");
                    }
                });
            }
            else
            {
                // No MainPage, let system handle (finish activity)
                Enabled = false;
                _activity.OnBackPressedDispatcher.OnBackPressed();
                Enabled = true;
            }
        }
    }
}
