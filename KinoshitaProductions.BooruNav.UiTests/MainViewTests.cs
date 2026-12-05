using System.Net;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;

namespace KinoshitaProductions.BooruNav.UiTests;

public class MainViewTests
{
    [AvaloniaFact]
    public void Clear_search_button_and_keyboard_deletion_can_be_undone()
    {
        const string query = "round_glasses landscape";
        using var client = new NozomiClient();
        var model = new MainViewModel(client, LocalizationService.Instance);
        var view = new MainView { DataContext = model };
        var window = new Window { Width = 400, Height = 620, Content = view };
        window.Show();
        try
        {
            var search = view.FindControl<TextBox>("SearchBox").ShouldNotBeNull();
            var clear = view.FindControl<Button>("ClearSearchButton").ShouldNotBeNull();
            Dispatcher.UIThread.RunJobs();
            clear.IsVisible.ShouldBeFalse();
            search.Focus().ShouldBeTrue();
            window.KeyTextInput(query);
            Dispatcher.UIThread.RunJobs();
            model.Query.ShouldBe(query);

            var center = new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2);
            var location = clear.TranslatePoint(center, window).ShouldNotBeNull();
            window.MouseMove(location);
            window.MouseDown(location, MouseButton.Left);
            window.MouseUp(location, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            model.Query.ShouldBeEmpty();
            clear.IsVisible.ShouldBeFalse();
            search.IsFocused.ShouldBeTrue();
            PressUndo();
            model.Query.ShouldBe(query);

            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            model.Query.ShouldBeEmpty();
            PressUndo();
            model.Query.ShouldBe(query);
        }
        finally
        {
            window.Close();
        }

        void PressUndo()
        {
            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Gallery_recycles_rows_and_keeps_preview_while_scrolling()
    {
        using var client = new NozomiClient();
        var model = new MainViewModel(client, LocalizationService.Instance);
        var view = new MainView { DataContext = model };
        var window = new Window { Width = 850, Height = 610, Content = view };
        window.Show();
        try
        {
            var uri = new Uri("fixture://gallery/image.webp");
            var media = new NozomiMedia(uri, uri, uri, false, 320, 240, "webp");
            var selected = new NozomiPost(1, [media], []);
            model.ShowPreview(selected);
            Dispatcher.UIThread.RunJobs();

            uint id = 1;
            for (var index = 0; index < 48; index++)
            {
                var row = new GalleryRow(model.Columns);
                for (var column = 0; column < model.Columns; column++, id++)
                    row.Tiles.Add(new GalleryTile(id == 1 ? selected : new NozomiPost(id, [media], [])));
                model.Rows.Add(row);
            }
            Dispatcher.UIThread.RunJobs();

            var scroll = view.FindControl<ScrollViewer>("GalleryScroll").ShouldNotBeNull();
            scroll.Extent.Height.ShouldBeGreaterThan(scroll.Viewport.Height * 2);
            var actualRows = scroll.GetVisualDescendants().OfType<UniformGrid>().Count();
            actualRows.ShouldBeGreaterThan(0);
            actualRows.ShouldBeLessThan(model.Rows.Count / 2);

            var firstTile = scroll.GetVisualDescendants().OfType<Button>()
                .First(button => button.Classes.Contains("tile")).DataContext.ShouldBeOfType<GalleryTile>();
            firstTile.Post.Id.ShouldBe(1u);
            scroll.Offset = new Vector(0, 1760);
            Dispatcher.UIThread.RunJobs();
            scroll.Offset.Y.ShouldBeGreaterThan(1000);
            scroll.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("tile"))
                .Select(button => button.DataContext).OfType<GalleryTile>()
                .ShouldNotContain(tile => tile.Post.Id == 1);

            scroll.Offset = default;
            Dispatcher.UIThread.RunJobs();
            scroll.Offset.Y.ShouldBe(0);
            scroll.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("tile"))
                .DataContext.ShouldBeOfType<GalleryTile>().Post.ShouldBeSameAs(selected);
            model.SelectedPost.ShouldBeSameAs(selected);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Rebound_image_ignores_a_late_response_for_the_previous_tile()
    {
        using var handler = new DelayedImageHandler();
        using var loader = new ImageLoader(new HttpClient(handler, disposeHandler: false));
        var remote = new RemoteImage(loader) { IsThumbnail = true };
        var window = new Window { Content = remote };
        window.Show();
        try
        {
            remote.Request = new ImageRequest(new Uri("https://fixture.invalid/old"));
            await handler.OldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            remote.Request = new ImageRequest(new Uri("https://fixture.invalid/new"));

            var image = remote.Children.OfType<Image>().Single();
            await WaitForAsync(() => image.Source is not null);
            var current = image.Source;
            handler.ReleaseOld.SetResult();
            await handler.OldFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));

            remote.Request = null;
            image.Source.ShouldBeNull();
            await Task.Delay(40);
            image.Source.ShouldBeNull();
            current.ShouldNotBeNull();
        }
        finally
        {
            handler.ReleaseOld.TrySetResult();
            window.Close();
        }
    }

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
            await Task.Delay(10, timeout.Token);
    }

    private sealed class DelayedImageHandler : HttpMessageHandler
    {
        public TaskCompletionSource OldStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseOld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource OldFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/old")
            {
                OldStarted.SetResult();
                await ReleaseOld.Task;
                OldFinished.SetResult();
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jqioAAAAASUVORK5CYII="))
            };
        }
    }
}
