using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class GallerySessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BooruChan-Session-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(_directory, "gallery-session.json");
    private GallerySessionStore Store => new(StorePath);

    [Fact]
    public async Task Resume_fetches_one_previous_page_and_keeps_the_saved_post_as_anchor()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "blue_sky", 17, 1714, 13, 0.25));
        using var handler = new PagesHandler();
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.Query.ShouldBe("blue_sky");
        handler.Requests.Count.ShouldBe(2);
        handler.Requests[0].Query.ShouldContain("pid=17");
        handler.Requests[1].Query.ShouldContain("pid=16");
        model.IsRestoringGallery.ShouldBeTrue();
        var restored = -1;
        model.ApplyPendingGalleryPosition((index, fraction) => { restored = index; fraction.ShouldBe(0.25); });
        restored.ShouldBe(43);
        model.CanLoadPrevious.ShouldBeTrue();
        model.IsRestoringGallery.ShouldBeFalse();
        await model.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task Scroll_saves_executed_query_and_page_even_if_search_box_has_an_unsubmitted_draft()
    {
        using var handler = new PagesHandler();
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync(); // An empty query is an intentional executed search, too.
        await model.LoadNextAsync();
        model.Query = "unsubmitted_draft";
        model.CaptureGalleryPosition(36, 0.5);
        await model.FlushGallerySessionAsync();
        var saved = (await Store.LoadAsync()).ShouldNotBeNull();
        saved.Query.ShouldBe("");
        saved.PageOffset.ShouldBe(1);
        saved.PostId.ShouldBe((uint)107);
        saved.IndexInPage.ShouldBe(6);
        saved.RowFraction.ShouldBe(0.5);
        File.ReadAllText(StorePath).ShouldNotContain("unsubmitted_draft");
    }

    [Fact]
    public async Task Missing_post_uses_nearby_position_and_optional_source_is_never_recreated()
    {
        await Store.SaveAsync(new(BooruSite.Nozomi.Id, "saved", 100, 9999));
        using var handler = new PagesHandler();
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.ActiveSite.Id.ShouldBe(BooruSite.Safebooru.Id);
        model.Sites.ShouldNotContain(site => site.Id == BooruSite.Nozomi.Id);
        handler.Requests.ShouldAllBe(uri => uri.Host == "safebooru.org");
        await model.FlushGallerySessionAsync();

        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "saved", 12, 9999, 8));
        handler.Requests.Clear();
        var restarted = Model(nozomi, http);
        await restarted.InitializeBoorusAsync();
        var index = -1;
        restarted.ApplyPendingGalleryPosition((value, _) => index = value);
        index.ShouldBe(38);
        handler.Requests.Count.ShouldBe(2);
        await restarted.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task Empty_saved_page_falls_back_once_instead_of_scanning_remote_library()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "saved", 999, 9999));
        using var handler = new PagesHandler { EmptyPage = 999 };
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        handler.Requests.Count.ShouldBe(2);
        handler.Requests[0].Query.ShouldContain("pid=999");
        handler.Requests[1].Query.ShouldContain("pid=0");
        model.ApplyPendingGalleryPosition((index, _) => index.ShouldBe(0));
        await model.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task New_search_wins_over_a_restore_response_already_in_flight()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "old_query", 7, 713));
        using var handler = new PagesHandler { HoldPage = 7 };
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        var restoring = model.InitializeBoorusAsync();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.Query = "new_query";
        await model.SearchAsync();
        handler.Release.TrySetResult();
        await restoring;
        model.ApplyPendingGalleryPosition((_, _) => throw new InvalidOperationException("Stale restore moved the gallery."));
        model.Query.ShouldBe("new_query");
        model.IsRestoringGallery.ShouldBeFalse();
        await model.FlushGallerySessionAsync();
        (await Store.LoadAsync()).ShouldNotBeNull().Query.ShouldBe("new_query");
    }

    [Fact]
    public async Task Earlier_pages_preserve_the_visible_post_and_do_not_rewind_forward_pagination()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "blue_sky", 3, 301));
        using var handler = new PagesHandler();
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.ApplyPendingGalleryPosition((index, _) => index.ShouldBe(30));
        model.CaptureGalleryPosition(0, 0.4);
        await model.LoadPreviousAsync();
        handler.Requests[^1].Query.ShouldContain("pid=1");
        model.ApplyPendingGalleryPosition((index, fraction) =>
        {
            index.ShouldBe(30);
            fraction.ShouldBe(0.4);
            model.Rows.SelectMany(row => row.Tiles).ElementAt(index).Post.Id.ShouldBe((uint)201);
        });
        await model.LoadNextAsync();
        handler.Requests[^1].Query.ShouldContain("pid=4");
        model.Rows.SelectMany(row => row.Tiles).Select(tile => tile.Post.Id).ShouldBe(
            Enumerable.Range(1, 4).SelectMany(page => Enumerable.Range(1, 30).Select(index => (uint)(page * 100 + index))));
        await model.LoadPreviousAsync();
        handler.Requests[^1].Query.ShouldContain("pid=0");
        model.CanLoadPrevious.ShouldBeFalse();
        model.ApplyPendingGalleryPosition((_, _) => { });
        await model.FlushGallerySessionAsync();
        (await Store.LoadAsync()).ShouldNotBeNull().PostId.ShouldBe((uint)201);
    }

    [Fact]
    public async Task Earlier_filtered_pages_are_scanned_in_bounded_batches_and_can_continue()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "blue_sky", 17, 1714, 13, AspectFilter: (int)GalleryAspectFilter.Portrait));
        using var handler = new PagesHandler { OnlyPortraitPage = 17 };
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.ApplyPendingGalleryPosition((index, _) => index.ShouldBe(13));
        model.ShowPreviousPageAction.ShouldBeTrue();
        handler.Requests.Count.ShouldBe(2);
        await model.LoadPreviousAsync();
        handler.Requests.Count.ShouldBe(5);
        handler.Requests[^1].Query.ShouldContain("pid=13");
        model.ShowPreviousPageAction.ShouldBeTrue();
        model.IsRestoringGallery.ShouldBeFalse();
        model.Rows.SelectMany(row => row.Tiles).Count().ShouldBe(30);
        await model.LoadPreviousAsync();
        handler.Requests.Count.ShouldBe(8);
        handler.Requests[^1].Query.ShouldContain("pid=10");
        await model.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task Earlier_page_failure_can_retry_without_losing_the_current_results()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "blue_sky", 17, 1714, 13));
        using var handler = new PagesHandler { FailPage = 16 };
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.ApplyPendingGalleryPosition((index, _) => index.ShouldBe(13));
        model.ShowPreviousPageAction.ShouldBeTrue();
        model.LoadFailed.ShouldBeFalse();
        handler.FailPage = -1;
        await model.LoadPreviousAsync();
        model.ApplyPendingGalleryPosition((index, _) => index.ShouldBe(43));
        model.ShowPreviousPageAction.ShouldBeFalse();
        model.Rows.SelectMany(row => row.Tiles).Count().ShouldBe(60);
        await model.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task New_search_discards_an_earlier_page_response_already_in_flight()
    {
        await Store.SaveAsync(new(BooruSite.Safebooru.Id, "old_query", 3, 301));
        using var handler = new PagesHandler { HoldPage = 1 };
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.ApplyPendingGalleryPosition((_, _) => { });
        var previous = model.LoadPreviousAsync();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        model.Query = "new_query";
        await model.SearchAsync();
        handler.Release.TrySetResult();
        await previous;
        model.ApplyPendingGalleryPosition((_, _) => throw new InvalidOperationException("Stale page moved the gallery."));
        model.Rows.SelectMany(row => row.Tiles).Select(tile => tile.Post.Id).ShouldBe(Enumerable.Range(1, 30).Select(id => (uint)id));
        model.CanLoadPrevious.ShouldBeFalse();
        await model.FlushGallerySessionAsync();
    }

    [Fact]
    public async Task Corrupt_session_is_ignored_and_store_never_serializes_booru_credentials()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(StorePath, "{broken");
        (await Store.LoadAsync()).ShouldBeNull();
        await Store.SaveAsync(new(BooruSite.Gelbooru.Id, "", AspectFilter: 3));
        var saved = await File.ReadAllTextAsync(StorePath);
        saved.ShouldNotContain("ApiKey");
        saved.ShouldNotContain("UserId");
        (await Store.LoadAsync()).ShouldNotBeNull().AspectFilter.ShouldBe(3);
        await File.WriteAllTextAsync(StorePath, "{\"SiteId\":\"https://user:secret@example.org/\",\"Query\":\"\"}");
        (await Store.LoadAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Lifecycle_checkpoint_persists_latest_scroll_without_waiting_for_the_debounce()
    {
        using var handler = new PagesHandler();
        using var http = new HttpClient(handler);
        using var nozomi = new NozomiClient();
        var model = Model(nozomi, http);
        await model.InitializeBoorusAsync();
        model.CaptureGalleryPosition(4, 0.2);
        model.CaptureGalleryPosition(8, 0.4);
        model.SaveGallerySessionCheckpoint();
        (await Store.LoadAsync()).ShouldNotBeNull().PostId.ShouldBe((uint)9);
        await model.FlushGallerySessionAsync();
        (await Store.LoadAsync()).ShouldNotBeNull().PostId.ShouldBe((uint)9);
    }

    private MainViewModel Model(NozomiClient nozomi, HttpClient http) =>
        new(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http), gallerySession: Store);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class PagesHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public int EmptyPage { get; init; } = -1;
        public int HoldPage { get; init; } = -1;
        public int FailPage { get; set; } = -1;
        public int OnlyPortraitPage { get; init; } = -1;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            var match = Regex.Match(uri.Query, @"(?:\?|&)pid=(\d+)");
            var page = int.Parse(match.Groups[1].Value);
            if (page == FailPage) throw new HttpRequestException("Fixture failure.");
            if (page == HoldPage)
            {
                Started.TrySetResult();
                // Deliberately ignore cancellation to exercise stale-response protection.
                await Release.Task;
            }
            var posts = page == EmptyPage ? [] : Enumerable.Range(1, 30).Select(index => new
            {
                id = page * 100 + index, file_url = "https://fixture.invalid/image.png",
                preview_url = "https://fixture.invalid/thumb.png", width = 600,
                height = OnlyPortraitPage < 0 || page == OnlyPortraitPage ? 800 : 400, rating = "s"
            }).ToArray();
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(posts), Encoding.UTF8, "application/json") };
        }
    }
}
