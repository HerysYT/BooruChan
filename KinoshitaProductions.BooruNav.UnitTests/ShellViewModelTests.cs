using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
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
        main.Sites.ShouldBe([BooruSite.Safebooru, BooruSite.Gelbooru]);

        await shell.InitializeAsync();

        main.Rows[0].Tiles[0].Post.SiteId.ShouldBe(BooruSite.Safebooru.Id);
        main.Rows[0].Tiles[0].Post.Id.ShouldBe(17u);
    }

    [Fact]
    public async Task Updating_falls_back_to_safebooru_when_the_old_default_nozomi_was_selected()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var catalog = new BooruCatalogStore(Path.Combine(directory.FullName, "boorus.json"));
            await catalog.SaveAsync(new BooruCatalogState(BooruSite.Nozomi.Id, []), token);
            using var nozomi = new NozomiClient();
            using var http = new HttpClient(new Fixture());
            var main = new MainViewModel(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http), catalog: catalog);

            await main.InitializeBoorusAsync();

            main.ActiveSite.ShouldBe(BooruSite.Safebooru);
            main.Sites.ShouldNotContain(BooruSite.Nozomi);
            main.Rows[0].Tiles[0].Post.SiteId.ShouldBe(BooruSite.Safebooru.Id);
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles())
                file.Delete();
            directory.Delete();
        }
    }

    [Fact]
    public async Task Switching_to_gelbooru_keeps_the_query_but_clears_old_results_on_401()
    {
        const string query = "round_glasses landscape -blue_sky";
        using var nozomi = new NozomiClient();
        using var fixture = new Fixture();
        using var http = new HttpClient(fixture, disposeHandler: false);
        var main = new MainViewModel(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http)) { Query = query };
        await main.InitializeBoorusAsync();
        main.ShowPreview(main.Rows[0].Tiles[0].Post);

        await main.ActivateBooruAsync(BooruSite.Gelbooru);

        main.ActiveSite.ShouldBe(BooruSite.Gelbooru);
        main.Query.ShouldBe(query);
        Uri.UnescapeDataString(fixture.LastRequest!.Query).ShouldContain("tags=" + query + "&");
        main.Rows.ShouldBeEmpty();
        main.SelectedPost.ShouldBeNull();
        main.RequiresCredentials.ShouldBeTrue();

        await main.ActivateBooruAsync(BooruSite.Safebooru, "portrait");
        main.Query.ShouldBe("portrait");
    }

    [Fact]
    public async Task Saving_the_same_profile_again_retries_a_transient_key_protection_failure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "boorus.json");
            var protector = new TransientKeyProtector();
            var catalog = new BooruCatalogStore(path, protector);
            await catalog.SaveAsync(new BooruCatalogState(BooruSite.Safebooru.Id, []), token);
            var previousJson = await File.ReadAllTextAsync(path, token);
            using var nozomi = new NozomiClient();
            using var http = new HttpClient(new Fixture());
            var main = new MainViewModel(nozomi, LocalizationService.Instance, remote: new RemoteBooruClient(http), catalog: catalog);
            await main.InitializeBoorusAsync();
            var updated = BooruSite.Safebooru with { UserId = "fixture-user", ApiKey = "fixture-retry-key" };

            protector.FailProtection = true;
            await main.SaveBooruAsync(updated, updated.Id);

            main.ActiveSite.ShouldBe(updated);
            (await File.ReadAllTextAsync(path, token)).ShouldBe(previousJson);
            protector.FailProtection = false;

            await main.SaveBooruAsync(updated, updated.Id);

            var reopened = await new BooruCatalogStore(path, new TransientKeyProtector()).LoadAsync(token);
            reopened.SelectedId.ShouldBe(updated.Id);
            reopened.SavedSites.ShouldHaveSingleItem().ShouldBe(updated);
            (await File.ReadAllTextAsync(path, token)).ShouldNotContain(updated.ApiKey);
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles())
                file.Delete();
            directory.Delete();
        }
    }

    private sealed class TransientKeyProtector : IBooruKeyProtector
    {
        public bool FailProtection { get; set; }

        public string Protect(string key) => FailProtection
            ? throw new CryptographicException("Synthetic protection failure.")
            : Convert.ToBase64String(Encoding.UTF8.GetBytes(key));

        public string? Unprotect(string protectedKey) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedKey));
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public Uri? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request.RequestUri!;
            return Task.FromResult(LastRequest.Host == "safebooru.org"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        [{"id":17,"file_url":"https://cdn.fixture.invalid/image.png","preview_url":"https://cdn.fixture.invalid/thumb.png","tags":"landscape","width":640,"height":360}]
                        """)
                }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }
}
