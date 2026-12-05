using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public class ShellViewModelTests
{
    [Fact]
    public async Task First_open_shows_the_gallery_and_loads_safebooru_without_a_welcome_page()
    {
        using var nozomi = new NozomiClient();
        using var http = new HttpClient(new Fixture());
        var main = new MainViewModel(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http));
        var shell = new ShellViewModel(main);

        shell.Current.ShouldBeSameAs(main);
        main.ActiveSite.ShouldBe(BooruSite.Safebooru);
        main.Sites.ShouldBe([BooruSite.Safebooru, BooruSite.Gelbooru, BooruSite.Nozomi]);

        await shell.InitializeAsync();

        main.Rows[0].Tiles[0].Post.SiteId.ShouldBe(BooruSite.Safebooru.Id);
        main.Rows[0].Tiles[0].Post.Id.ShouldBe(17u);
    }

    [Fact]
    public async Task Switching_to_gelbooru_clears_old_results_and_exposes_connection_action_on_401()
    {
        using var nozomi = new NozomiClient();
        using var http = new HttpClient(new Fixture());
        var main = new MainViewModel(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http));
        await main.InitializeBoorusAsync();
        main.ShowPreview(main.Rows[0].Tiles[0].Post);

        await main.ActivateBooruAsync(BooruSite.Gelbooru);

        main.ActiveSite.ShouldBe(BooruSite.Gelbooru);
        main.Rows.ShouldBeEmpty();
        main.SelectedPost.ShouldBeNull();
        main.RequiresCredentials.ShouldBeTrue();
    }

    private sealed class Fixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.Host == "safebooru.org"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        [{"id":17,"file_url":"https://cdn.fixture.invalid/image.png","preview_url":"https://cdn.fixture.invalid/thumb.png","tags":"landscape","width":640,"height":360}]
                        """)
                }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }
}
