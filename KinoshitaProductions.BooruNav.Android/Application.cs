using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using KinoshitaProductions.BooruNav.Media;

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
            App.BooruKeyProtector = new AndroidBooruKeyProtector();
            VideoPlayback.CreateSession = () => new AndroidVideoPlaybackSession();
            return base.CustomizeAppBuilder(builder)
            .WithInterFont();
        }
    }
}
