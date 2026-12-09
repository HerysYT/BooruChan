using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Boorus;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class RemoteBooruMultiRatingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static BooruSite Legacy => new("Legacy", new Uri("https://fixture.invalid/"), BooruEngine.Dapi);
    private static BooruSite Danbooru => Legacy with { Engine = BooruEngine.Danbooru };
    private const string Posts = """
        [{"id":1,"rating":"general","file_url":"/1.jpg"},
         {"id":2,"rating":"safe","file_url":"/2.jpg"},
         {"id":3,"rating":"questionable","file_url":"/3.jpg"},
         {"id":4,"rating":"explicit","file_url":"/4.jpg"},
         {"id":5,"file_url":"/5.jpg"},
         {"id":6,"rating":"future_value","file_url":"/6.jpg"}]
        """;

    [Fact]
    public void Selection_migrates_single_rating_and_distinguishes_explicit_none()
    {
        ContentRatings.Available(BooruSite.Nozomi).ShouldBe(ContentRatingFilter.None);
        ContentRatings.GetSelection(BooruSite.Nozomi).ShouldBe(ContentRatingFilter.All);
        ContentRatings.Available(Legacy).ShouldBe((ContentRatingFilter)13);
        ContentRatings.Available(BooruSite.Safebooru).ShouldBe(ContentRatingFilter.All);
        ContentRatings.Available(BooruSite.Gelbooru).ShouldBe(ContentRatingFilter.All);
        ContentRatings.Available(Danbooru).ShouldBe(ContentRatingFilter.All);
        ContentRatings.GetSelection(Legacy).ShouldBe((ContentRatingFilter)13);
        ContentRatings.GetSelection(Legacy with { Rating = ContentRating.Sensitive }).ShouldBe((ContentRatingFilter)13);
        ContentRatings.GetSelection(BooruSite.Safebooru with { Rating = ContentRating.Unknown }).ShouldBe(ContentRatingFilter.All);
        ContentRatings.GetSelection(BooruSite.Gelbooru with { Rating = ContentRating.Questionable })
            .ShouldBe(ContentRatingFilter.Questionable);
        ContentRatings.GetSelection(BooruSite.Gelbooru with
            { Rating = ContentRating.Explicit, VisibleRatings = ContentRatingFilter.None })
            .ShouldBe(ContentRatingFilter.None);
        ContentRatings.GetSelection(Legacy with { VisibleRatings = (ContentRatingFilter)255 })
            .ShouldBe((ContentRatingFilter)13);
        ContentRatings.ToFilter(ContentRating.Unknown).ShouldBe(ContentRatingFilter.None);
        ContentRatings.ToFilter(ContentRating.All).ShouldBe(ContentRatingFilter.All);
    }

    [Fact]
    public async Task Every_modern_combination_excludes_unselected_and_unknown_metadata()
    {
        for (int mask = 0; mask <= 15; mask++)
        {
            using var handler = new Fixture(Posts);
            using var http = new HttpClient(handler);
            var result = await new RemoteBooruClient(http).SearchAsync(BooruSite.Safebooru, "landscape", 0, 6,
                (ContentRatingFilter)mask, Token);
            var expected = Enumerable.Range(1, 6).Where(id => mask == 15 ||
                id <= 4 && (mask & (1 << (id - 1))) != 0).Select(id => (uint)id);
            result.Posts.Select(post => post.Id).ShouldBe(expected);
            handler.Calls.ShouldBe(mask == 0 ? 0 : 1);
            result.HasMore.ShouldBe(mask != 0);
            result.NextOffset.ShouldBe(1);
        }
    }

    [Fact]
    public async Task None_does_not_need_network_or_credentials_and_honors_cancellation()
    {
        using var handler = new Fixture("invalid response which must not be fetched");
        using var http = new HttpClient(handler);
        var client = new RemoteBooruClient(http);
        var result = await client.SearchAsync(BooruSite.Gelbooru with { UserId = "partial" }, "", 3, 20,
            ContentRatingFilter.None, Token);
        result.Posts.ShouldBeEmpty();
        result.HasMore.ShouldBeFalse();
        result.NextOffset.ShouldBe(4);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => client.SearchAsync(BooruSite.Gelbooru, "", 0, 20,
            ContentRatingFilter.None, canceled.Token));
        handler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Dapi_multi_selection_removes_conflicting_rating_clauses_and_keeps_pagination()
    {
        using var handler = new Fixture("""
            <posts count="20"><post id="4" rating="e" file_url="/4.jpg" />
            <post id="5" file_url="/5.jpg" /></posts>
            """);
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).SearchAsync(BooruSite.Safebooru,
            "round_glasses rating:explicit -rating:general ~RATING:q is:nsfw -is:safe -rain", 2, 2,
            ContentRatingFilter.Safe | ContentRatingFilter.Sensitive, Token);
        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=round_glasses -rain&");
        result.Posts.ShouldBeEmpty();
        result.HasMore.ShouldBeTrue();
        result.NextOffset.ShouldBe(3);
    }

    [Fact]
    public async Task Danbooru_OR_is_sent_but_wrong_server_metadata_is_still_rejected()
    {
        using var handler = new Fixture(Posts);
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).SearchAsync(Danbooru, "landscape rating:e", 0, 6,
            ContentRatingFilter.Safe | ContentRatingFilter.Questionable, Token);
        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=landscape rating:g,q&");
        result.Posts.Select(post => post.Id).ShouldBe([1u, 3u]);
    }

    [Theory]
    [InlineData(ContentRatingFilter.Safe, "general")]
    [InlineData(ContentRatingFilter.Sensitive, "safe")]
    [InlineData(ContentRatingFilter.Questionable, "questionable")]
    [InlineData(ContentRatingFilter.Explicit, "explicit")]
    public async Task Single_flag_uses_provider_specific_server_rating(ContentRatingFilter selection, string remote)
    {
        using var handler = new Fixture("[]");
        using var http = new HttpClient(handler);
        await new RemoteBooruClient(http).SearchAsync(BooruSite.Safebooru, "landscape rating:e", 0, 20, selection, Token);
        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=landscape rating:" + remote + "&");
    }

    [Fact]
    public async Task Unsupported_bits_do_not_enable_content_and_legacy_all_preserves_old_behavior()
    {
        using var handler = new Fixture(Posts);
        using var http = new HttpClient(handler);
        var client = new RemoteBooruClient(http);
        var empty = await client.SearchAsync(Legacy, "", 0, 6, ContentRatingFilter.Sensitive | (ContentRatingFilter)64, Token);
        empty.Posts.ShouldBeEmpty();
        handler.Calls.ShouldBe(0);
        var all = await client.SearchAsync(Legacy, "rating:q landscape", 0, 6, ContentRatings.Available(Legacy), Token);
        all.Posts.Count.ShouldBe(6);
        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=rating:q landscape&");
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => client.SearchAsync(Legacy, "", 0, 6,
            ContentRating.Sensitive, Token));
    }

    private sealed class Fixture(string body) : HttpMessageHandler
    {
        public Uri? Url { get; private set; }
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            Url = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
