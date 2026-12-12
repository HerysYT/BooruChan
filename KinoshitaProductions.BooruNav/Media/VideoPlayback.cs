using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.Media;

public static class VideoPlayback
{
    public static Func<IVideoPlaybackSession>? CreateSession { get; set; }

    public static bool IsAvailable => CreateSession is not null;
}

public interface IVideoPlaybackSession : IAsyncDisposable
{
    Control Surface { get; }
    event Action<VideoPlaybackState>? StateChanged;
    Task StartAsync(Uri source, int volume);
    Task StartAsync(NozomiMedia media, int volume) => StartAsync(media.MediaUrl, volume);
    Task SetVolumeAsync(int volume);
    Task SetPausedAsync(bool paused);
    Task SeekAsync(double position);
}

public enum VideoPlaybackPhase { Loading, Playing, Paused, Ended, Failed }

public sealed record VideoPlaybackState(VideoPlaybackPhase Phase, TimeSpan Position = default,
    TimeSpan Duration = default, double? BufferProgress = null, string? StatusKey = null);
