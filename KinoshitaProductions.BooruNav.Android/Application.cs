using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace KinoshitaProductions.BooruNav.Android
{
    [Application]
    public class Application : AvaloniaAndroidApplication<App>
    {
        protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
        {
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            App.BackgroundDownloads = new AndroidBackgroundDownloadService();
            return base.CustomizeAppBuilder(builder)
            .WithInterFont();
        }
    }
}
