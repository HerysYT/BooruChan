using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using NativeSurface = Android.Views.Surface;

namespace KinoshitaProductions.BooruNav.Android;

internal sealed class AndroidVideoPlaybackSession : IVideoPlaybackSession
{
    private readonly object _queueGate = new();
    private readonly HandlerThread _thread = new("BooruChan video");
    private readonly Handler _handler;
    private readonly AndroidVideoSurface _surface;
    private readonly Timer _timer;
    private MediaPlayer? _player;
    private NativeSurface? _display;
    private Uri? _source;
    private volatile Task? _disposeTask;
    private bool _prepared;
    private bool _rendered;
    private bool _paused;
    private int _volume;
    private bool _foreground = MainActivity.IsForeground;
    private VideoPlaybackPhase _phase = VideoPlaybackPhase.Loading;
    private double? _bufferProgress;
    private int _pollQueued;

    public AndroidVideoPlaybackSession()
    {
        _thread.Start();
        _handler = new Handler(_thread.Looper!);
        _surface = new AndroidVideoSurface(this);
        _timer = new Timer(Poll, null, 250, 250);
        MainActivity.ForegroundChanged += OnForegroundChanged;
    }

    public Control Surface => _surface;
    public event Action<VideoPlaybackState>? StateChanged;

    public Task StartAsync(Uri source, int volume) => RunAsync(() =>
    {
        _source = source;
        _volume = Math.Clamp(volume, 0, 100);
        _paused = false;
        PreparePlayer();
    });

    public Task SetVolumeAsync(int volume) => RunAsync(() =>
    {
        _volume = Math.Clamp(volume, 0, 100);
        _player?.SetVolume(_volume / 100f, _volume / 100f);
    });

    public Task SetPausedAsync(bool paused) => RunAsync(() =>
    {
        _paused = paused;
        if (!paused && _phase == VideoPlaybackPhase.Failed)
            PreparePlayer();
        else if (_prepared)
        {
            if (!paused && _phase == VideoPlaybackPhase.Ended)
            {
                _player!.SeekTo(0, MediaPlayerSeekMode.ClosestSync);
                _phase = VideoPlaybackPhase.Paused;
            }
            ApplyPlayback();
        }
    });

    public Task SeekAsync(double position) => RunAsync(() =>
    {
        if (!_prepared || _player is null || !double.IsFinite(position))
            return;
        _player.SeekTo((long)(Math.Clamp(position, 0, 1) * _player.Duration), MediaPlayerSeekMode.ClosestSync);
    });

    private void PreparePlayer()
    {
        ReleasePlayer();
        _phase = VideoPlaybackPhase.Loading;
        _rendered = false;
        _bufferProgress = null;
        Publish();
        if (_source is null || _display is null)
            return;

        var player = new MediaPlayer();
        _player = player;
        player.Prepared += OnPrepared;
        player.Completion += OnCompleted;
        player.Error += OnError;
        player.Info += OnInfo;
        player.BufferingUpdate += OnBuffering;
        player.VideoSizeChanged += OnVideoSizeChanged;
        player.SetSurface(_display);
        player.SetVolume(_volume / 100f, _volume / 100f);
        if (_source.IsFile)
            player.SetDataSource(_source.LocalPath);
        else
        {
            using var address = global::Android.Net.Uri.Parse(_source.AbsoluteUri)!;
            player.SetDataSource(global::Android.App.Application.Context, address, new Dictionary<string, string>
            {
                ["User-Agent"] = NozomiClient.UserAgent,
                ["Referer"] = MediaRefererHandler.For(_source).AbsoluteUri
            });
        }
        player.PrepareAsync();
    }

    private void OnPrepared(object? sender, EventArgs e) => Guard(() =>
    {
        if (!ReferenceEquals(sender, _player))
            return;
        _prepared = true;
        _surface.SetVideoSize(_player!.VideoWidth, _player.VideoHeight);
        ApplyPlayback();
    });

    private void ApplyPlayback()
    {
        if (_player is null || !_prepared || _phase == VideoPlaybackPhase.Ended)
            return;
        if (_paused || !_foreground || _display is null)
        {
            if (_player.IsPlaying)
                _player.Pause();
            _phase = VideoPlaybackPhase.Paused;
        }
        else
        {
            _player.SetVolume(_volume / 100f, _volume / 100f);
            _player.Start();
            _phase = _rendered ? VideoPlaybackPhase.Playing : VideoPlaybackPhase.Loading;
        }
        Publish();
    }

    private void OnCompleted(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _player)) return;
        _phase = VideoPlaybackPhase.Ended;
        Publish();
    }

    private void OnError(object? sender, MediaPlayer.ErrorEventArgs e)
    {
        e.Handled = true;
        if (!ReferenceEquals(sender, _player)) return;
        _prepared = false;
        _phase = VideoPlaybackPhase.Failed;
        Publish();
    }

    private void OnInfo(object? sender, MediaPlayer.InfoEventArgs e) => Guard(() =>
    {
        if (!ReferenceEquals(sender, _player)) return;
        if (e.What == MediaInfo.VideoRenderingStart)
            _rendered = true;
        if (e.What == MediaInfo.BufferingStart && !_paused && _foreground && _display is not null)
            _phase = VideoPlaybackPhase.Loading;
        else if (e.What is MediaInfo.BufferingEnd or MediaInfo.VideoRenderingStart)
            _phase = _paused || !_foreground || _display is null ? VideoPlaybackPhase.Paused
                : _rendered ? VideoPlaybackPhase.Playing : VideoPlaybackPhase.Loading;
        Publish();
    });

    private void OnBuffering(object? sender, MediaPlayer.BufferingUpdateEventArgs e)
    {
        if (!ReferenceEquals(sender, _player)) return;
        _bufferProgress = Math.Clamp(e.Percent / 100d, 0, 1);
        Publish();
    }

    private void OnVideoSizeChanged(object? sender, MediaPlayer.VideoSizeChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _player))
            _surface.SetVideoSize(e.Width, e.Height);
    }

    private void OnForegroundChanged(bool foreground) => _ = RunAsync(() =>
    {
        _foreground = foreground;
        if (_phase != VideoPlaybackPhase.Ended)
            ApplyPlayback();
    });

    private void Poll(object? state)
    {
        if (Interlocked.Exchange(ref _pollQueued, 1) != 0) return;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try { await RunAsync(Publish); }
        finally { Interlocked.Exchange(ref _pollQueued, 0); }
    }

    private void Publish()
    {
        if (_disposeTask is not null) return;
        var position = _prepared ? Math.Max(0, _player?.CurrentPosition ?? 0) : 0;
        var duration = _prepared ? Math.Max(0, _player?.Duration ?? 0) : 0;
        StateChanged?.Invoke(new VideoPlaybackState(_phase,
            TimeSpan.FromMilliseconds(position), TimeSpan.FromMilliseconds(duration), _bufferProgress));
    }

    private Task RunAsync(Action operation, bool runWhileClosing = false)
    {
        lock (_queueGate)
        {
            if (_disposeTask is not null) return Task.CompletedTask;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_handler.Post(() =>
            {
                try { Guard(operation, runWhileClosing); }
                finally { completion.TrySetResult(); }
            }))
                completion.TrySetResult();
            return completion.Task;
        }
    }

    private void Guard(Action operation, bool runWhileClosing = false)
    {
        if (_disposeTask is not null && !runWhileClosing) return;
        try { operation(); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Android video operation failed: {0}", error.GetType().Name);
            _prepared = false;
            _phase = VideoPlaybackPhase.Failed;
            Publish();
        }
    }

    internal void AttachTexture(SurfaceTexture texture)
    {
        _ = RunAsync(() =>
        {
            _player?.SetSurface(null);
            _display?.Dispose();
            _display = new NativeSurface(texture);
            if (_player is null || _phase == VideoPlaybackPhase.Failed)
                PreparePlayer();
            else
            {
                _player.SetSurface(_display);
                ApplyPlayback();
            }
        });
    }

    internal async void DetachTexture(SurfaceTexture texture)
    {
        Task detached;
        lock (_queueGate)
            detached = _disposeTask ?? RunAsync(() =>
            {
                _player?.SetSurface(null);
                _display?.Dispose();
                _display = null;
                ApplyPlayback();
            }, runWhileClosing: true);
        try { await detached; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Android video detach failed: {0}", error.GetType().Name);
        }
        finally
        {
            texture.Release();
            texture.Dispose();
        }
    }

    private void ReleasePlayer()
    {
        _prepared = false;
        if (_player is not { } player) return;
        _player = null;
        player.Prepared -= OnPrepared;
        player.Completion -= OnCompleted;
        player.Error -= OnError;
        player.Info -= OnInfo;
        player.BufferingUpdate -= OnBuffering;
        player.VideoSizeChanged -= OnVideoSizeChanged;
        try { player.Release(); }
        finally { player.Dispose(); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_queueGate)
        {
            if (_disposeTask is not null) return new ValueTask(_disposeTask);
            MainActivity.ForegroundChanged -= OnForegroundChanged;
            _timer.Dispose();
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = Task.Run(async () =>
            {
                await released.Task;
                _thread.Join();
                _handler.Dispose();
                _thread.Dispose();
            });
            void ReleaseNativeResources()
            {
                try { ReleasePlayer(); }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning("Android video release failed: {0}", error.GetType().Name);
                }
                finally
                {
                    try { _display?.Dispose(); }
                    catch (Exception error)
                    {
                        System.Diagnostics.Trace.TraceWarning("Android video surface release failed: {0}", error.GetType().Name);
                    }
                    finally
                    {
                        _display = null;
                        try { _thread.QuitSafely(); }
                        finally { released.TrySetResult(); }
                    }
                }
            }
            if (!_handler.Post(ReleaseNativeResources))
                _ = Task.Run(() =>
                {
                    // A stopped looper cannot accept cleanup. Wait out its last callback first.
                    _thread.Join();
                    ReleaseNativeResources();
                });
            return new ValueTask(_disposeTask);
        }
    }
}

internal sealed class AndroidVideoSurface(AndroidVideoPlaybackSession session) : NativeControlHost
{
    private TextureView? _view;
    private int _videoWidth;
    private int _videoHeight;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var context = (parent as AndroidViewControlHandle)?.View.Context ?? global::Android.App.Application.Context;
        _view = new TextureView(context);
        _view.SetOpaque(false);
        _view.SurfaceTextureListener = new TextureListener(this, session);
        return new AndroidViewControlHandle(_view);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        base.DestroyNativeControlCore(control);
        _view = null;
    }

    public void SetVideoSize(int width, int height) => Dispatcher.UIThread.Post(() =>
    {
        _videoWidth = width;
        _videoHeight = height;
        FitVideo();
    });

    private void FitVideo()
    {
        if (_view is not { Width: > 0, Height: > 0 } view || _videoWidth <= 0 || _videoHeight <= 0) return;
        var scale = Math.Min((float)view.Width / _videoWidth, (float)view.Height / _videoHeight);
        using var transform = new Matrix();
        transform.SetScale(_videoWidth * scale / view.Width, _videoHeight * scale / view.Height,
            view.Width / 2f, view.Height / 2f);
        view.SetTransform(transform);
    }

    private sealed class TextureListener(AndroidVideoSurface host, AndroidVideoPlaybackSession owner)
        : Java.Lang.Object, TextureView.ISurfaceTextureListener
    {
        public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height)
        {
            host.FitVideo();
            owner.AttachTexture(surface);
        }

        public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
        {
            // The media thread detaches first, then releases this texture.
            owner.DetachTexture(surface);
            return false;
        }

        public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) => host.FitVideo();
        public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }
    }
}
