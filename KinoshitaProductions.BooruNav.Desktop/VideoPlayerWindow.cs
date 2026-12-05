using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace KinoshitaProductions.BooruNav.Desktop;

internal sealed class VideoPlayerWindow : Window
{
    private readonly Uri _uri;
    private readonly VideoSurface _surface = new();
    private readonly Button _play = new() { Content = Text("Player_Pause"), MinWidth = 100 };
    private readonly Button _mute = new() { Content = Text("Player_Mute"), MinWidth = 100 };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, IsEnabled = false };
    private readonly TextBlock _time = new() { Text = "00:00 / 00:00", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { Text = Text("Player_VideoLoading"), TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LibVLC? _vlc;
    private MediaPlayer? _player;
    private VlcMedia? _media;
    private Task _pendingOperation = Task.CompletedTask;
    private bool _updatingSeek;
    private bool _draggingSeek;
    private bool _closing;
    private bool _released;
    private bool _failed;
    private bool _muted;

    public VideoPlayerWindow(Uri uri, string title)
    {
        _uri = uri;
        Title = title;
        Width = 1000;
        Height = 740;
        MinWidth = 520;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        RequestedThemeVariant = ThemeVariant.Dark;
        Background = new SolidColorBrush(Color.Parse("#10141C"));

        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        layout.Children.Add(_surface);
        var controls = new StackPanel { Spacing = 10, Margin = new Thickness(20, 12) };
        controls.Children.Add(_seek);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        buttons.Children.Add(_play);
        buttons.Children.Add(_mute);
        buttons.Children.Add(_time);
        controls.Children.Add(buttons);
        controls.Children.Add(_status);
        Grid.SetRow(controls, 1);
        layout.Children.Add(controls);
        Content = layout;

        AutomationProperties.SetName(_seek, Text("Player_Position"));
        _play.Click += async (_, _) => await TogglePlaybackAsync();
        _mute.Click += (_, _) =>
        {
            if (_player == null || _closing) return;
            _muted = !_muted;
            _player.Mute = _muted;
            _mute.Content = Text(_muted ? "Player_Unmute" : "Player_Mute");
        };
        _seek.AddHandler(PointerPressedEvent, (_, _) => _draggingSeek = true,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _seek.AddHandler(PointerReleasedEvent, (_, _) => _draggingSeek = false,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _seek.PointerCaptureLost += (_, _) => _draggingSeek = false;
        _seek.PropertyChanged += (_, change) =>
        {
            if (change.Property == Slider.ValueProperty && !_updatingSeek && !_closing && _player?.IsSeekable == true)
                _player.Position = (float)_seek.Value;
        };
        _timer.Tick += (_, _) => UpdatePlayback();
        Opened += async (_, _) => await StartAsync();
        Closing += OnClosing;
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Space && e.Source is not Slider && e.Source is not Button)
            {
                await TogglePlaybackAsync();
                e.Handled = true;
            }
        };
    }

    private async Task StartAsync()
    {
        try
        {
            Core.Initialize();
            _vlc = new LibVLC("--no-video-title-show", "--network-caching=1000", "--no-snapshot-preview");
            _vlc.SetUserAgent("BooruNav", NozomiClient.UserAgent);
            _player = new MediaPlayer(_vlc);
            _player.EncounteredError += OnPlaybackError;
            _surface.AttachPlayer(_player);
            _media = new VlcMedia(_vlc, _uri);
            if (_uri.Scheme is "https" or "http")
                _media.AddOption($":http-referrer={MediaRefererHandler.For(_uri)}");
            _media.AddOption(":http-reconnect");
            _media.AddOption(":http-timeout=15");
            _player.Media = _media;
            await PlayAsync();
            if (!_closing) _timer.Start();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to initialize video playback: {0}", exception.Message);
            ShowError(Text("Gallery_VideoUnavailable"));
            _play.IsEnabled = false;
            _mute.IsEnabled = false;
        }
    }

    private async Task PlayAsync()
    {
        if (_player == null || _closing || !_pendingOperation.IsCompleted) return;
        _play.IsEnabled = false;
        _failed = false;
        _status.Text = Text("Player_VideoLoading");
        var player = _player;
        var operation = Task.Run(() =>
        {
            if (player.State is VLCState.Ended or VLCState.Error)
                player.Stop();
            return player.Play();
        });
        _pendingOperation = operation;
        try
        {
            if (!await operation) ShowError(Text("Player_VideoRetry"));
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to start video: {0}", exception.Message);
            ShowError(Text("Player_VideoRetry"));
        }
        finally
        {
            if (!_closing) _play.IsEnabled = true;
        }
    }

    private async Task TogglePlaybackAsync()
    {
        if (_player == null || _closing || !_pendingOperation.IsCompleted) return;
        if (_player.IsPlaying) _player.SetPause(true);
        else if (_player.State == VLCState.Paused) _player.SetPause(false);
        else await PlayAsync();
        if (!_closing) UpdatePlayback();
    }

    private void UpdatePlayback()
    {
        if (_player == null || _closing) return;
        var state = _player.State;
        // The audio output can be recreated after seeking or before its first decoded packet.
        if (_player.Mute != _muted)
            _player.Mute = _muted;
        _play.Content = Text(state == VLCState.Playing ? "Player_Pause" : "Player_Play");
        _seek.IsEnabled = _player.IsSeekable;
        if (!_draggingSeek)
        {
            _updatingSeek = true;
            _seek.Value = Math.Clamp(_player.Position, 0, 1);
            _updatingSeek = false;
        }
        _time.Text = $"{FormatTime(_player.Time)} / {FormatTime(_player.Length)}";
        if (_failed) return;
        _status.Text = state switch
        {
            VLCState.Playing => "",
            VLCState.Paused => Text("Player_VideoPaused"),
            VLCState.Ended => Text("Player_VideoEnded"),
            VLCState.Error => Text("Player_VideoRetry"),
            _ => Text("Player_VideoLoading")
        };
    }

    private static string FormatTime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"mm\:ss");
    }

    private void OnPlaybackError(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing) ShowError(Text("Player_VideoRetry"));
    });

    private void ShowError(string message)
    {
        _failed = true;
        _status.Text = message;
        _play.Content = Text("Player_Play");
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_released) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        _play.IsEnabled = false;
        _mute.IsEnabled = false;
        _seek.IsEnabled = false;
        _status.Text = Text("Player_VideoClosing");

        try
        {
            await _pendingOperation;
        }
        catch (Exception)
        {
            // A failed open still needs to release the native player.
        }

        if (_player != null)
        {
            _player.EncounteredError -= OnPlaybackError;
            // Stop joins VLC threads. Keep the UI and native window alive until it completes.
            await Task.Run(_player.Stop);
            _surface.AttachPlayer(null);
            _player.Dispose();
        }
        _media?.Dispose();
        _vlc?.Dispose();
        _released = true;
        Close();
    }

    private static string Text(string key) => LocalizationService.Instance.Get(key);
}
