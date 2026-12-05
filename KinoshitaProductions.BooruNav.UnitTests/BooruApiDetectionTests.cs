using System.Net;
using System.Net.Http.Headers;
using KinoshitaProductions.BooruNav.Boorus;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class BooruApiDetectionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Uri Address = new("https://fixture.invalid/catalog/");

    [Theory]
    [InlineData("""{"post":[{"id":42,"file_url":"/original.jpg"}]}""")]
    [InlineData("""<posts count="0"/>""")]
    [InlineData("[]")]
    public async Task Public_dapi_is_detected_without_credentials(string body)
    {
        using var handler = new ProbeHandler(_ => Json(body));
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).DetectApiAsync(Address, Token);
        result.ShouldBe(new BooruApiDetection(BooruEngine.Dapi, false));
        handler.Paths.ShouldBe(["/catalog/index.php"]);
    }

    [Fact]
    public async Task Danbooru_is_detected_after_the_dapi_route_returns_html()
    {
        using var handler = new ProbeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("index.php")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html><body>Site</body></html>") }
            : Json("""[{"id":42,"tag_string":"landscape","file_url":"/full.png"}]"""));
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).DetectApiAsync(Address, Token);
        result.ShouldBe(new BooruApiDetection(BooruEngine.Danbooru, false));
        handler.Paths.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Authentication_on_one_route_does_not_hide_a_public_alternative()
    {
        using var handler = new ProbeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("index.php")
            ? Json("""{"error":"API key required"}""", HttpStatusCode.Unauthorized)
            : Json("[]"));
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).DetectApiAsync(Address, Token);
        result.ShouldBe(new BooruApiDetection(BooruEngine.Danbooru, false));
        handler.Paths.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Structured_api_authentication_is_reported_after_the_alternative_is_checked()
    {
        using var handler = new ProbeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("index.php")
            ? Json("""{"success":false,"reason":"Missing api_key"}""", HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var result = await new RemoteBooruClient(http).DetectApiAsync(Address, Token);
        result.ShouldBe(new BooruApiDetection(BooruEngine.Dapi, true));
        handler.Paths.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("""<html><body>Access denied. Authentication required</body></html>""")]
    [InlineData("""{"message":"Access denied"}""")]
    [InlineData("""[{"id":1,"title":"Not a post"}]""")]
    public async Task Generic_errors_and_pages_are_not_identified_as_booru_apis(string body)
    {
        using var handler = new ProbeHandler(_ => Json(body));
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(Address, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task Invalid_https_address_and_cancelled_detection_make_no_requests()
    {
        using var handler = new ProbeHandler(_ => Json("[]"));
        using var http = new HttpClient(handler);
        var client = new RemoteBooruClient(http);
        await Should.ThrowAsync<ArgumentException>(() => client.DetectApiAsync(new Uri("http://fixture.invalid/"), Token));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => client.DetectApiAsync(Address, cancelled.Token));
        handler.Paths.ShouldBeEmpty();
    }

    [Fact]
    public async Task Integrated_nozomi_is_recognized_without_probing_incompatible_endpoints()
    {
        using var handler = new ProbeHandler(_ => throw new InvalidOperationException("No request expected."));
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(BooruSite.Nozomi.BaseUri, Token))
            .ShouldBe(new BooruApiDetection(BooruEngine.Nozomi, false));
        handler.Paths.ShouldBeEmpty();
    }

    [Fact]
    public async Task Gelbooru_can_be_detected_without_requiring_a_key_when_the_api_is_public()
    {
        using var handler = new ProbeHandler(_ => Json("[]"));
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(BooruSite.Gelbooru.BaseUri, Token))
            .ShouldBe(new BooruApiDetection(BooruEngine.Dapi, false));
    }

    [Fact]
    public async Task Html_forbidden_response_is_not_presented_as_a_request_for_credentials()
    {
        using var handler = new ProbeHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<html>Authentication required by gateway</html>", System.Text.Encoding.UTF8, "text/html")
        });
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(Address, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task Structured_php_api_is_detected_when_the_server_labels_it_as_html()
    {
        using var handler = new ProbeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""[{"post_id":42,"file_url":"/original.jpg"}]""",
                System.Text.Encoding.UTF8, "text/html")
        });
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(Address, Token))
            .ShouldBe(new BooruApiDetection(BooruEngine.Dapi, false));
    }

    [Fact]
    public async Task Oversized_non_api_page_does_not_prevent_probing_the_other_endpoint()
    {
        using var handler = new ProbeHandler(request =>
        {
            var response = Json("[]");
            if (request.RequestUri!.AbsolutePath.EndsWith("index.php"))
                response.Content.Headers.ContentLength = 8 * 1024 * 1024 + 1;
            return response;
        });
        using var http = new HttpClient(handler);
        (await new RemoteBooruClient(http).DetectApiAsync(Address, Token))
            .ShouldBe(new BooruApiDetection(BooruEngine.Danbooru, false));
        handler.Paths.Count.ShouldBe(2);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return response;
    }

    private sealed class ProbeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization.ShouldBeNull();
            request.RequestUri!.Query.ShouldNotContain("api_key");
            request.RequestUri.Query.ShouldNotContain("user_id");
            request.RequestUri.Query.ShouldContain("limit=1");
            Paths.Add(request.RequestUri.AbsolutePath);
            return Task.FromResult(reply(request));
        }
    }
}
