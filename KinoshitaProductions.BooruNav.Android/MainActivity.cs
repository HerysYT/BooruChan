using Android.App;
using Android.Content.PM;
using Avalonia;
using Avalonia.Android;

namespace KinoshitaProductions.BooruNav.Android;

[Activity(
    Label = "Booruちゃん",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/booruchan",
    MainLauncher = true,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
}
