using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.ScreenshotTests;

public class VideoVolumeScreenshots
{
    [AvaloniaFact]
    public async Task Phone_video_volume_at_35_percent()
    {
        var text = LocalizationService.Instance;
        var previousLanguage = text.CurrentLanguage;
        var previousFactory = VideoPlayback.CreateSession;
        var session = new VolumeSession();
        VideoPlayback.CreateSession = () => session;
        text.SetLanguage(CultureInfo.GetCultureInfo("pt-BR"));
        using var client = new NozomiClient();
        var model = new MainViewModel(client, text) { StartVideosMuted = false, VideoVolume = 35 };
        var view = new MainView { DataContext = model };
        view.Classes.Add("mobile");
        var window = new Window { Width = 320, Height = 760, Content = view };
        try
        {
            window.Show();
            var thumbnail = new Uri("fixture://gallery/video.webp");
            var source = new Uri("https://media.example.invalid/video.mp4");
            model.ShowPreview(new NozomiPost(1, [new NozomiMedia(thumbnail, thumbnail, source, true, 640, 480, "mp4")], []));
            Dispatcher.UIThread.RunJobs();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (!session.Started) await Task.Delay(10, deadline.Token);
            session.Report(new(VideoPlaybackPhase.Playing, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(48)));
            Dispatcher.UIThread.RunJobs();
            session.Volume.ShouldBe(35);
            view.FindControl<Slider>("PreviewVolumeSlider").ShouldNotBeNull().Value.ShouldBe(35);
            var shot = Screenshot.OfWindow(window, "video-volume/Phone320.Volume35", ThemeVariant.Dark);
            using (shot.Frame)
                shot.Frame.PixelSize.Width.ShouldBe(320);
        }
        finally
        {
            window.Close();
            VideoPlayback.CreateSession = previousFactory;
            text.SetLanguage(previousLanguage);
        }
    }

    private sealed class VolumeSession : IVideoPlaybackSession
    {
        public Control Surface { get; } = new Border();
        public event Action<VideoPlaybackState>? StateChanged;
        public bool Started { get; private set; }
        public int Volume { get; private set; }

        public Task StartAsync(Uri source, int volume)
        {
            Volume = volume;
            Started = true;
            return Task.CompletedTask;
        }

        public void Report(VideoPlaybackState state) => StateChanged?.Invoke(state);
        public Task SetVolumeAsync(int volume) { Volume = volume; return Task.CompletedTask; }
        public Task SetPausedAsync(bool paused) => Task.CompletedTask;
        public Task SeekAsync(double position) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
