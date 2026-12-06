using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace KinoshitaProductions.BooruNav.Controls;

public sealed class RemoteImage : Panel
{
    public static readonly StyledProperty<ImageRequest?> RequestProperty =
        AvaloniaProperty.Register<RemoteImage, ImageRequest?>(nameof(Request));
    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<RemoteImage, Stretch>(nameof(Stretch), Stretch.Uniform);

    private readonly Image _image = new();
    private readonly TextBlock _status = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        IsHitTestVisible = false
    };
    private readonly Button _retry = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(8),
        IsVisible = false,
        MinHeight = 48,
        MinWidth = 48
    };

    private readonly ImageLoader? _loader;
    private CancellationTokenSource? _load;
    private ImageRequest? _request;

    public RemoteImage() : this(null) { }

    public RemoteImage(ImageLoader? loader)
    {
        _loader = loader;
        ClipToBounds = true;
        Children.Add(_image);
        Children.Add(_status);
        Children.Add(_retry);
        _retry.Bind(ContentControl.ContentProperty, new Binding("[Gallery_RetryImage]")
        {
            Source = LocalizationService.Instance
        });
        _retry.Bind(AutomationProperties.NameProperty, new Binding("[Gallery_RetryImage]")
        {
            Source = LocalizationService.Instance
        });
        _retry.Click += (_, e) =>
        {
            e.Handled = true;
            UpdateImage(force: true);
        };
    }

    public ImageRequest? Request { get => GetValue(RequestProperty); set => SetValue(RequestProperty, value); }
    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    public int DecodeSize { get; set; } = 400;
    public bool IsThumbnail { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateImage();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Reset();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RequestProperty)
            UpdateImage();
        else if (change.Property == StretchProperty)
            _image.Stretch = Stretch;
    }

    private void UpdateImage(bool force = false)
    {
        if (!this.IsAttachedToVisualTree() || !force && Request == _request)
            return;

        Reset();
        if (Request is not { } request)
            return;

        if ((_loader ?? App.Services?.GetService<ImageLoader>()) is not { } loader)
            return;

        _request = request;
        var load = new CancellationTokenSource();
        _load = load;
        _status.Text = IsThumbnail ? null : LocalizationService.Instance.Get("Gallery_LoadingImage");
        _ = LoadAsync(loader, request, load);
    }

    private async Task LoadAsync(ImageLoader loader, ImageRequest request, CancellationTokenSource load)
    {
        var token = load.Token;
        bool usingFallback = false;
        try
        {
            var pending = LoadPrimaryAsync(loader, request, token);
            if (!IsThumbnail && !pending.IsCompletedSuccessfully && request.Fallback is { } preview && preview != request.Url)
            {
                try
                {
                    if (await loader.LoadCachedThumbnailAsync(preview, token) is { } placeholder)
                    {
                        if (pending.IsCompletedSuccessfully)
                            placeholder.Dispose();
                        else
                            Display(placeholder, load, token);
                    }
                }
                catch (Exception error)
                {
                    if (!token.IsCancellationRequested)
                        Trace.TraceWarning("Unable to decode cached preview: {0}", error.Message);
                }
            }

            (Bitmap Bitmap, GifAnimation? Animation) result;
            try
            {
                result = await pending;
            }
            catch (Exception) when (!token.IsCancellationRequested && request.Fallback is { } fallback && fallback != request.Url)
            {
                usingFallback = true;
                if (ReferenceEquals(_load, load) && _image.Source is not null)
                {
                    _retry.IsVisible = true;
                    return;
                }
                result = (await loader.LoadAsync(fallback, 0, 0, DecodeSize, true, token), null);
            }

            using var animation = result.Animation;
            Display(result.Bitmap, load, token);
            if (usingFallback && ReferenceEquals(_load, load) && !token.IsCancellationRequested)
                _retry.IsVisible = true;

            if (animation is not null)
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(animation.CurrentDelay, token);
                    while (!IsEffectivelyVisible)
                        await Task.Delay(250, token);

                    var frame = await Task.Run(animation.DecodeNext, token);
                    Display(frame, load, token);
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_load, load))
            {
                if (_image.Source is null)
                    _status.Text = LocalizationService.Instance.Get("Gallery_ImageUnavailable");
                _retry.IsVisible = true;
                Trace.TraceWarning("Unable to load gallery image: {0}", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_load, load))
                _load = null;
            load.Dispose();
        }
    }

    private async Task<(Bitmap Bitmap, GifAnimation? Animation)> LoadPrimaryAsync(ImageLoader loader,
        ImageRequest request, CancellationToken token)
    {
        if (!IsThumbnail && request.AnimateGif)
            return await loader.LoadAnimatedPreviewAsync(request.Url, request.Width, request.Height, DecodeSize, token);
        return (await loader.LoadAsync(request.Url, request.Width, request.Height, DecodeSize, IsThumbnail, token), null);
    }

    private void Display(Bitmap bitmap, CancellationTokenSource load, CancellationToken token)
    {
        // A recycled cell may already represent a different post when this decode finishes.
        if (!ReferenceEquals(_load, load) || token.IsCancellationRequested)
        {
            bitmap.Dispose();
            return;
        }

        var previous = _image.Source as Bitmap;
        _image.Source = bitmap;
        _status.Text = null;
        _retry.IsVisible = false;
        previous?.Dispose();
    }

    private void Reset()
    {
        var load = _load;
        _load = null;
        _request = null;
        load?.Cancel();
        var bitmap = _image.Source as Bitmap;
        _image.Source = null;
        bitmap?.Dispose();
        _status.Text = null;
        _retry.IsVisible = false;
    }
}
