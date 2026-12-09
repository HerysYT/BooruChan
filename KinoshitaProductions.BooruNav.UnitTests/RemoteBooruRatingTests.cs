using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Nozomi;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class RemoteBooruRatingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("general", ContentRating.Safe)]
    [InlineData("g", ContentRating.Safe)]
    [InlineData("sensitive", ContentRating.Sensitive)]
    [InlineData("s", ContentRating.Sensitive)]
    [InlineData("safe", ContentRating.Sensitive)]
    [InlineData("q", ContentRating.Questionable)]
    [InlineData("questionable", ContentRating.Questionable)]
    [InlineData("e", ContentRating.Explicit)]
    [InlineData("explicit", ContentRating.Explicit)]
    [InlineData(null, ContentRating.Unknown)]
    [InlineData("unclassified", ContentRating.Unknown)]
    public void Modern_ratings_keep_general_distinct_from_sensitive(string? raw, ContentRating expected)
    {
        ContentRatings.Parse(BooruSite.Gelbooru, raw).ShouldBe(expected);
        ContentRatings.Parse(new BooruSite("Danbooru", new Uri("https://fixture.invalid/"), BooruEngine.Danbooru), raw)
            .ShouldBe(expected);
    }

    [Fact]
    public void Supported_choices_follow_each_provider_and_legacy_safe_stays_safe()
    {
        ContentRatings.Choices(BooruSite.Nozomi).ShouldBe([ContentRating.All]);
        ContentRatings.Choices(BooruSite.Gelbooru).ShouldContain(ContentRating.Sensitive);
        var legacy = new BooruSite("Legacy", new Uri("https://fixture.invalid/"), BooruEngine.Dapi);
        ContentRatings.Choices(legacy).ShouldNotContain(ContentRating.Sensitive);
        ContentRatings.Parse(legacy, "safe").ShouldBe(ContentRating.Safe);
        ContentRatings.Parse(legacy, "s").ShouldBe(ContentRating.Safe);
        ContentRatings.Apply(legacy, "round_glasses", ContentRating.Safe).ShouldBe("round_glasses rating:safe");
        Should.Throw<ArgumentOutOfRangeException>(() => ContentRatings.Apply(BooruSite.Nozomi, "", ContentRating.Safe));
        Should.Throw<ArgumentOutOfRangeException>(() => ContentRatings.Apply(BooruSite.Gelbooru, "", ContentRating.Unknown));
    }

    [Fact]
    public void Safebooru_uses_its_actual_general_and_safe_api_values()
    {
        ContentRatings.Apply(BooruSite.Safebooru, "round_glasses", ContentRating.Safe)
            .ShouldBe("round_glasses rating:general");
        ContentRatings.Apply(BooruSite.Safebooru, "round_glasses", ContentRating.Sensitive)
            .ShouldBe("round_glasses rating:safe");
        ContentRatings.Parse(BooruSite.Safebooru, "general").ShouldBe(ContentRating.Safe);
        ContentRatings.Parse(BooruSite.Safebooru, "safe").ShouldBe(ContentRating.Sensitive);
    }

    [Fact]
    public async Task Gelbooru_keeps_rating_clauses_and_applies_the_visible_filter()
    {
        using var handler = new Fixture("""
            {"@attributes":{"count":40},"post":[
              {"id":1,"rating":"sensitive","file_url":"https://fixture.invalid/1.png"},
              {"id":2,"rating":"questionable","file_url":"https://fixture.invalid/2.png"},
              {"id":3,"rating":"explicit","file_url":"https://fixture.invalid/3.png"},
              {"id":4,"file_url":"https://fixture.invalid/4.png"}]}
            """);
        using var http = new HttpClient(handler);
        const string query = "round_glasses -rating:general -rain sort:id:desc";
        var result = await new RemoteBooruClient(http).SearchAsync(BooruSite.Gelbooru, query, 2, 4,
            ContentRatingFilter.Safe | ContentRatingFilter.Sensitive, Token);

        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=" + query + "&");
        result.Posts.Select(post => post.Id).ShouldBe([1u]);
        result.Posts.Single().Rating.ShouldBe(ContentRating.Sensitive);
        result.HasMore.ShouldBeTrue();
        result.NextOffset.ShouldBe(3);
    }

    [Fact]
    public async Task Xml_filter_rejects_unknown_and_preserves_pagination_when_entire_page_is_filtered()
    {
        using var handler = new Fixture("""
            <posts count="10"><post id="1" rating="e" file_url="/1.jpg" />
            <post id="2" file_url="/2.jpg" /></posts>
            """);
        using var http = new HttpClient(handler);
        var site = new BooruSite("Legacy", new Uri("https://fixture.invalid/"), BooruEngine.Dapi);
        var result = await new RemoteBooruClient(http).SearchAsync(site, "", 0, 2, ContentRating.Safe, Token);

        result.Posts.ShouldBeEmpty();
        result.HasMore.ShouldBeTrue();
        result.NextOffset.ShouldBe(1);
    }

    [Fact]
    public async Task Existing_all_ratings_overload_preserves_query_and_unknown_posts()
    {
        using var handler = new Fixture("""[{"id":8,"file_url":"/8.jpg"}]""");
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).SearchAsync(BooruSite.Safebooru, "rating:safe round_glasses", 0, 30, Token);

        result.Posts.Single().Rating.ShouldBe(ContentRating.Unknown);
        Uri.UnescapeDataString(handler.Url!.Query).ShouldContain("tags=rating:safe round_glasses");
    }

    [Fact]
    public void Favorites_created_before_ratings_remain_unknown_when_deserialized()
    {
        var post = JsonSerializer.Deserialize<NozomiPost>("""
            {"Id":17,"MediaItems":[],"Tags":[]}
            """).ShouldNotBeNull();
        post.Rating.ShouldBe(ContentRating.Unknown);
        post.SiteId.ShouldBe(BooruSite.Nozomi.Id);
    }

    private sealed class Fixture(string body) : HttpMessageHandler
    {
        public Uri? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Url = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
