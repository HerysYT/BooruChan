using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;
using SkiaSharp;
using Xunit;

namespace KinoshitaProductions.BooruNav.ScreenshotTests;

public class GalleryActionsScreenshots(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task Selection_and_post_actions_at_desktop_and_android_sizes()
    {
        var text = LocalizationService.Instance;
        var previousLanguage = text.CurrentLanguage;
        text.SetLanguage(CultureInfo.GetCultureInfo("pt-BR"));
        try
        {
            foreach (var mobile in new[] { false, true })
            foreach (var selection in new[] { true, false })
            {
                using var fixture = new DemoGallery();
                var model = fixture.CreateModel();
                await model.SearchAsync();
                var view = new MainView { DataContext = model };
                if (mobile) view.Classes.Add("mobile");
                var window = new Window { Width = mobile ? 390 : 1180, Height = 760, Content = view };
                window.Show();
                try
                {
                    if (selection)
                    {
                        model.ToggleBulkSelection();
                        foreach (var tile in model.Rows.SelectMany(row => row.Tiles).Take(3))
                            model.ToggleBulkPost(tile);
                    }
                    else
                    {
                        model.ShowPreview(model.Rows[0].Tiles[0].Post);
                        Dispatcher.UIThread.RunJobs();
                        view.FindControl<Button>("PostTagsButton").ShouldNotBeNull()
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Dispatcher.UIThread.RunJobs();
                        var tags = view.FindControl<ItemsControl>("PreviewTags").ShouldNotBeNull();
                        var excluded = tags.GetVisualDescendants().OfType<Button>()
                            .Single(button => button.DataContext is PostTagViewModel tag && tag.Name == "clouds");
                        excluded.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        excluded.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    Dispatcher.UIThread.RunJobs();
                    var token = TestContext.Current.CancellationToken;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    while (view.GetVisualDescendants().OfType<RemoteImage>().Where(image => image.IsEffectivelyVisible)
                        .Any(image => image.Children.OfType<Image>().Single().Source is null))
                        await Task.Delay(20, deadline.Token);

                    var name = $"gallery-actions/{(mobile ? "Android" : "Desktop")}.{(selection ? "Selection" : "PostTags")}";
                    var shot = Screenshot.OfWindow(window, name, ThemeVariant.Dark);
                    using (shot.Frame)
                        shot.Frame.PixelSize.Width.ShouldBe(mobile ? 390 : 1180);
                    output.WriteLine($"wrote {shot.Path}");
                }
                finally { window.Close(); }
            }
        }
        finally { text.SetLanguage(previousLanguage); }
    }

    [AvaloniaTheory]
    [InlineData(320, false)]
    [InlineData(360, false)]
    [InlineData(320, true)]
    [InlineData(360, true)]
    public async Task Phone_gallery_and_fullscreen_media_have_readable_controls(int width, bool preview)
    {
        var text = LocalizationService.Instance;
        var previousLanguage = text.CurrentLanguage;
        text.SetLanguage(CultureInfo.GetCultureInfo("pt-BR"));
        using var fixture = new DemoGallery();
        var model = fixture.CreateModel();
        await model.SearchAsync();
        var view = new MainView { DataContext = model };
        view.Classes.Add("mobile");
        var window = new Window { Width = width, Height = 760, Content = view };
        window.Show();
        try
        {
            if (preview)
                model.ShowPreview(model.Rows[0].Tiles[0].Post);
            Dispatcher.UIThread.RunJobs();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (view.GetVisualDescendants().OfType<RemoteImage>().Where(image => image.IsEffectivelyVisible)
                .Any(image => image.Children.OfType<Image>().Single().Source is null))
                await Task.Delay(20, deadline.Token);
            var shot = Screenshot.OfWindow(window,
                $"gallery-actions/Phone{width}.{(preview ? "Viewer" : "Gallery")}", ThemeVariant.Dark);
            using (shot.Frame)
                shot.Frame.PixelSize.Width.ShouldBe(width);
            output.WriteLine($"wrote {shot.Path}");
        }
        finally
        {
            window.Close();
            text.SetLanguage(previousLanguage);
        }
    }

    [AvaloniaTheory]
    [InlineData(320, false)]
    [InlineData(360, false)]
    [InlineData(320, true)]
    [InlineData(360, true)]
    public async Task Phone_options_and_bottom_selection_actions_are_readable(int width, bool selection)
    {
        var text = LocalizationService.Instance;
        var previousLanguage = text.CurrentLanguage;
        text.SetLanguage(CultureInfo.GetCultureInfo("pt-BR"));
        using var fixture = new DemoGallery();
        var model = fixture.CreateModel();
        await model.SearchAsync();
        var view = new MainView { DataContext = model };
        view.Classes.Add("mobile");
        var window = new Window { Width = width, Height = 760, Content = view };
        window.Show();
        try
        {
            if (selection)
            {
                model.ToggleBulkSelection();
            }
            else
            {
                var options = view.FindControl<Button>("MobileGalleryOptionsButton").ShouldNotBeNull();
                var center = options.TranslatePoint(new Point(options.Bounds.Width / 2, options.Bounds.Height / 2), window)
                    .ShouldNotBeNull();
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
            }
            Dispatcher.UIThread.RunJobs();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (view.GetVisualDescendants().OfType<RemoteImage>().Where(image => image.IsEffectivelyVisible)
                .Any(image => image.Children.OfType<Image>().Single().Source is null))
                await Task.Delay(20, deadline.Token);
            if (selection)
            {
                var tiles = model.Rows.SelectMany(row => row.Tiles).Take(4).ToArray();
                var saved = tiles[1];
                var savedPost = saved.Post;
                var fileName = DownloadFileNames.Canonical(savedPost, savedPost.MediaItems[0], null);
                typeof(MainViewModel).GetMethod("AddDownloadedFile", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(model, [fileName, savedPost]);
                saved.IsDownloaded.ShouldBeTrue();
                foreach (var tile in tiles)
                    model.ToggleBulkPost(tile);
                model.BulkSelectedCount.ShouldBe(3);
                Dispatcher.UIThread.RunJobs();
                saved.IsDownloaded.ShouldBeTrue();
                var savedTile = view.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Classes.Contains("tile") &&
                        button.DataContext is GalleryTile tile && tile.IsDownloaded);
                savedTile.IsEnabled.ShouldBeFalse();
                var marker = savedTile.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Classes.Contains("downloaded-mark"));
                marker.Classes.Contains("downloaded").ShouldBeTrue();
                marker.IsEffectivelyVisible.ShouldBeTrue();
            }
            var shot = Screenshot.OfWindow(window,
                $"gallery-actions/Phone{width}.{(selection ? "Selection" : "Options")}", ThemeVariant.Dark);
            using (shot.Frame)
                shot.Frame.PixelSize.Width.ShouldBe(width);
            output.WriteLine($"wrote {shot.Path}");
        }
        finally
        {
            view.FindControl<Button>("MobileGalleryOptionsButton")?.Flyout?.Hide();
            window.Close();
            text.SetLanguage(previousLanguage);
        }
    }

    private sealed class DemoGallery : IDisposable
    {
        private readonly IServiceProvider _previous = BooruNav.App.Services;
        private readonly HttpClient _http = new(new DemoTransport());
        private readonly ImageLoader _images;
        private readonly NozomiClient _nozomi;

        public DemoGallery()
        {
            _images = new ImageLoader(_http);
            _nozomi = new NozomiClient(_http);
            // XAML controls resolve this loader through the real composition root.
            typeof(BooruNav.App).GetProperty(nameof(BooruNav.App.Services), BindingFlags.Public | BindingFlags.Static)!
                .SetValue(null, new ImageServices(_previous, _images));
        }

        public MainViewModel CreateModel() => new(_nozomi, LocalizationService.Instance,
            remote: new RemoteBooruClient(_http)) { Query = "landscape round_glasses" };

        public void Dispose()
        {
            typeof(BooruNav.App).GetProperty(nameof(BooruNav.App.Services), BindingFlags.Public | BindingFlags.Static)!
                .SetValue(null, _previous);
            _nozomi.Dispose();
            _images.Dispose();
            _http.Dispose();
        }
    }

    private sealed class ImageServices(IServiceProvider previous, ImageLoader images) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(DownloadFolderStore)) return null;
            return serviceType == typeof(ImageLoader) ? images : previous.GetService(serviceType);
        }
    }

    private sealed class DemoTransport : HttpMessageHandler
    {
        private readonly byte[][] _images = Enumerable.Range(0, 8).Select(CreateLandscape).ToArray();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "demo.invalid")
            {
                var index = int.Parse(Path.GetFileNameWithoutExtension(request.RequestUri.AbsolutePath), CultureInfo.InvariantCulture);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(_images[index])
                });
            }

            var posts = Enumerable.Range(0, _images.Length).Select(index => new
            {
                id = index + 1,
                file_url = $"https://demo.invalid/{index}.png",
                rating = "s",
                width = 640,
                height = 480,
                tags = "demo_artist highres blue_sky clouds landscape round_glasses sunset water",
                tag_string_artist = "demo_artist",
                tag_string_meta = "highres"
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { post = posts }))
            });
        }

        private static byte[] CreateLandscape(int index)
        {
            using var surface = SKSurface.Create(new SKImageInfo(640, 480));
            var canvas = surface.Canvas;
            var sky = new[] { new SKColor(144, 181, 208), new SKColor(196, 147, 159), new SKColor(121, 159, 167), new SKColor(177, 164, 195) };
            canvas.Clear(sky[index % sky.Length]);
            using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(249, 224, 175) };
            canvas.DrawCircle(470 - index * 18, 110, 45, paint);
            using var distant = new SKPath();
            distant.MoveTo(0, 340);
            distant.LineTo(180, 135 + index * 8);
            distant.LineTo(335, 322);
            distant.LineTo(480, 180);
            distant.LineTo(640, 335);
            distant.LineTo(640, 480);
            distant.LineTo(0, 480);
            distant.Close();
            paint.Color = new SKColor(82, 102, 120);
            canvas.DrawPath(distant, paint);
            paint.Color = new SKColor(49, 91, 102);
            canvas.DrawOval(180, 415, 500, 145, paint);
            paint.Color = new SKColor(90, 141, 154);
            canvas.DrawRect(0, 410, 640, 70, paint);
            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }
}
