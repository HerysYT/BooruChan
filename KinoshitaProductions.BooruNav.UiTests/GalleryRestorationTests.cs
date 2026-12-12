using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UiTests;

public class GalleryRestorationTests
{
    [AvaloniaFact]
    public async Task Mobile_gallery_scrolls_both_directions_after_restore_and_keeps_position_when_reattached()
    {
        using var fixture = new Fixture();
        await fixture.Store.SaveAsync(new(BooruSite.Safebooru.Id, "landscape", 3, 305, 4, 0.25));
        var model = fixture.Model();
        await model.InitializeBoorusAsync();
        var view = new MainView { DataContext = model };
        view.Classes.Add("mobile");
        var window = new Window { Width = 390, Height = 760, Content = view };
        window.Show();
        try
        {
            var scroll = view.FindControl<ScrollViewer>("GalleryScroll").ShouldNotBeNull();
            await WaitForAsync(() => !model.IsRestoringGallery && scroll.Offset.Y > 0);
            FirstVisible().ShouldBe((uint)305);
            scroll.Offset = new Vector(0, MainView.RowHeight);
            await WaitForAsync(() => fixture.Handler.Pages.Contains(1) && !model.IsLoading && !model.IsRestoringGallery);
            FirstVisible().ShouldBe((uint)203);
            scroll.Offset = default;
            await WaitForAsync(() => fixture.Handler.Pages.Contains(0) && !model.IsLoading && !model.IsRestoringGallery);
            FirstVisible().ShouldBe((uint)101);
            model.CanLoadPrevious.ShouldBeFalse();
            view.FindControl<Button>("PreviousPageButton").ShouldNotBeNull().IsVisible.ShouldBeFalse();

            scroll.Offset = new Vector(0, scroll.Extent.Height);
            await WaitForAsync(() => fixture.Handler.Pages.Contains(4) && !model.IsLoading);
            var posts = model.Rows.SelectMany(row => row.Tiles).Select(tile => tile.Post.Id).ToArray();
            posts.Distinct().Count().ShouldBe(posts.Length);
            scroll.Offset = new Vector(0, MainView.RowHeight * 3.25);
            Dispatcher.UIThread.RunJobs();
            var visible = FirstVisible();
            var offset = scroll.Offset.Y;
            var requests = fixture.Handler.Pages.Count;
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            window.Content = view;
            await WaitForAsync(() => !model.IsRestoringGallery);
            FirstVisible().ShouldBe(visible);
            scroll.Offset.Y.ShouldBe(offset, 1);
            fixture.Handler.Pages.Count.ShouldBe(requests);

            uint FirstVisible() => model.Rows.SelectMany(row => row.Tiles)
                .ElementAt((int)(scroll.Offset.Y / MainView.RowHeight) * model.Columns).Post.Id;
        }
        finally { window.Close(); }
        await model.FlushGallerySessionAsync();
    }

    [AvaloniaFact]
    public async Task Short_filtered_gallery_offers_previous_results_without_requiring_scroll_movement()
    {
        using var fixture = new Fixture();
        fixture.Handler.Sparse = true;
        await fixture.Store.SaveAsync(new(BooruSite.Safebooru.Id, "landscape", 3, 301, AspectFilter: (int)GalleryAspectFilter.Portrait));
        var model = fixture.Model();
        await model.InitializeBoorusAsync();
        var view = new MainView { DataContext = model };
        view.Classes.Add("mobile");
        var window = new Window { Width = 390, Height = 760, Content = view };
        window.Show();
        try
        {
            var scroll = view.FindControl<ScrollViewer>("GalleryScroll").ShouldNotBeNull();
            var previous = view.FindControl<Button>("PreviousPageButton").ShouldNotBeNull();
            await WaitForAsync(() => !model.IsRestoringGallery && !model.IsLoading);
            scroll.Offset.Y.ShouldBe(0);
            previous.IsEffectivelyVisible.ShouldBeTrue();
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => fixture.Handler.Pages.Contains(1) && !model.IsRestoringGallery && !model.IsLoading);
            model.Rows.SelectMany(row => row.Tiles).Any(tile => tile.Post.Id == 101).ShouldBeTrue();
        }
        finally { window.Close(); }
        await model.FlushGallerySessionAsync();
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        do
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, deadline.Token);
        } while (true);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IServiceProvider _previous = BooruNav.App.Services;
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("booruchan-gallery-restore-");
        public PagesHandler Handler { get; } = new();
        private readonly HttpClient _http;
        private readonly ImageLoader _images;
        private readonly NozomiClient _nozomi;
        public GallerySessionStore Store { get; }

        public Fixture()
        {
            _http = new HttpClient(Handler);
            _images = new ImageLoader(_http);
            _nozomi = new NozomiClient(_http);
            Store = new GallerySessionStore(Path.Combine(_directory.FullName, "session.json"));
            typeof(BooruNav.App).GetProperty(nameof(BooruNav.App.Services), BindingFlags.Public | BindingFlags.Static)!
                .SetValue(null, new ImageServices(_previous, _images));
        }

        public MainViewModel Model() => new(_nozomi, LocalizationService.Instance,
            remote: new RemoteBooruClient(_http), gallerySession: Store);

        public void Dispose()
        {
            typeof(BooruNav.App).GetProperty(nameof(BooruNav.App.Services), BindingFlags.Public | BindingFlags.Static)!
                .SetValue(null, _previous);
            _images.Dispose();
            _nozomi.Dispose();
            _http.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class ImageServices(IServiceProvider previous, ImageLoader images) : IServiceProvider
    {
        public object? GetService(Type type)
        {
            if (type == typeof(DownloadFolderStore)) return null;
            return type == typeof(ImageLoader) ? images : previous.GetService(type);
        }
    }

    private sealed class PagesHandler : HttpMessageHandler
    {
        public List<int> Pages { get; } = [];
        public bool Sparse { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "fixture.invalid")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var page = int.Parse(Regex.Match(request.RequestUri.Query, @"(?:\?|&)pid=(\d+)").Groups[1].Value);
            Pages.Add(page);
            var posts = Enumerable.Range(1, 30).Select(index => new
            {
                id = page * 100 + index, file_url = "https://fixture.invalid/image.png",
                preview_url = "https://fixture.invalid/thumb.png", width = 600,
                height = !Sparse || page < 4 && index == 1 ? 800 : 400, rating = "s"
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(posts), Encoding.UTF8, "application/json")
            });
        }
    }
}
