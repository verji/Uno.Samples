using Android.App;
using Android.Content.PM;
using Android.Views;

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
}
