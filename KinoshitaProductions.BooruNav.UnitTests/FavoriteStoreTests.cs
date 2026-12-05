using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class FavoriteStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BooruNav-Favorites-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(_directory, "favorites.json");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Missing_file_is_empty_and_snapshots_survive_a_new_store_instance()
    {
        var store = new FavoriteStore(StorePath);
        (await store.ListAsync(Token)).ShouldBeEmpty();

        var change = await store.ToggleAsync(Post(123), Token);
        change.IsFavorite.ShouldBeTrue();
        var reloaded = await new FavoriteStore(StorePath).ListAsync(Token);

        reloaded.Count.ShouldBe(1);
        reloaded[0].Id.ShouldBe(123u);
        reloaded[0].MediaItems.Count.ShouldBe(2);
        reloaded[0].MediaItems[1].IsVideo.ShouldBeTrue();
        reloaded[0].MediaItems[1].MediaUrl.ShouldBe(new Uri("https://fixture.invalid/123.webm"));
        reloaded[0].Tags.ShouldBe(new[] { "landscape", "day" });
        Directory.GetFiles(_directory, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public async Task Latest_favorite_is_first_and_toggling_off_preserves_the_others()
    {
        var first = new FavoriteStore(StorePath);
        var second = new FavoriteStore(StorePath);
        await first.ToggleAsync(Post(1), Token);
        await second.ToggleAsync(Post(2), Token);
        (await first.ListAsync(Token)).Select(post => post.Id).ShouldBe(new uint[] { 2, 1 });

        var removed = await first.ToggleAsync(Post(1), Token);
        removed.IsFavorite.ShouldBeFalse();
        removed.Posts.Select(post => post.Id).ShouldBe(new uint[] { 2 });
        await second.ToggleAsync(Post(1), Token);
        (await first.ListAsync(Token)).Select(post => post.Id).ShouldBe(new uint[] { 1, 2 });
    }

    [Fact]
    public async Task Concurrent_store_instances_do_not_lose_each_others_changes()
    {
        var tasks = Enumerable.Range(1, 20).Select(id =>
            new FavoriteStore(StorePath).ToggleAsync(Post((uint)id), Token));
        await Task.WhenAll(tasks);

        var favorites = await new FavoriteStore(StorePath).ListAsync(Token);
        favorites.Select(post => post.Id).Order().ShouldBe(Enumerable.Range(1, 20).Select(id => (uint)id));
        Directory.GetFiles(_directory, "*.tmp").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("invalid json")]
    [InlineData("null")]
    [InlineData("[{\"Id\":123,\"MediaItems\":[],\"Tags\":[] }]")]
    public async Task Invalid_file_is_reported_and_preserved_when_toggling(string content)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(StorePath, content, Token);
        var store = new FavoriteStore(StorePath);

        await Should.ThrowAsync<InvalidDataException>(() => store.ListAsync(Token));
        await Should.ThrowAsync<InvalidDataException>(() => store.ToggleAsync(Post(456), Token));

        (await File.ReadAllTextAsync(StorePath, Token)).ShouldBe(content);
    }

    [Fact]
    public async Task Cancelling_while_another_instance_holds_the_lock_preserves_the_file()
    {
        var store = new FavoriteStore(StorePath);
        await store.ToggleAsync(Post(1), Token);
        string before = await File.ReadAllTextAsync(StorePath, Token);
        using (var lease = new FileStream(StorePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(150));
            await Should.ThrowAsync<OperationCanceledException>(() => store.ToggleAsync(Post(2), cancellation.Token));
        }

        (await File.ReadAllTextAsync(StorePath, Token)).ShouldBe(before);
        (await store.ListAsync(Token)).Single().Id.ShouldBe(1u);
    }

    [Fact]
    public async Task Invalid_snapshot_cannot_overwrite_existing_favorites()
    {
        var store = new FavoriteStore(StorePath);
        await store.ToggleAsync(Post(1), Token);

        await Should.ThrowAsync<InvalidDataException>(() => store.ToggleAsync(new NozomiPost(2, [], []), Token));

        (await store.ListAsync(Token)).Single().Id.ShouldBe(1u);
    }

    [Fact]
    public async Task Equal_ids_from_different_sites_survive_reload_and_are_removed_independently()
    {
        var store = new FavoriteStore(StorePath);
        var nozomi = Post(123);
        var other = Post(123) with
        {
            SiteId = "https://safebooru.org/",
            SourcePage = new Uri("https://safebooru.org/index.php?page=post&s=view&id=123")
        };
        await store.ToggleAsync(nozomi, Token);
        await store.ToggleAsync(other, Token);

        var reloaded = await new FavoriteStore(StorePath).ListAsync(Token);
        reloaded.Select(post => (post.SiteId, post.Id)).ShouldBe(new[]
        {
            (other.SiteId, 123u), (nozomi.SiteId, 123u)
        });
        reloaded[0].PostUrl.ShouldBe(other.SourcePage);
        var removed = await store.ToggleAsync(other, Token);
        removed.IsFavorite.ShouldBeFalse();
        removed.Posts.Single().SiteId.ShouldBe(nozomi.SiteId);
        (await store.ListAsync(Token)).Single().MediaItems.ShouldBe(nozomi.MediaItems);
    }

    [Fact]
    public async Task V3_favorites_without_site_identity_remain_nozomi_and_keep_all_media()
    {
        Directory.CreateDirectory(_directory);
        var legacy = JsonSerializer.SerializeToNode(Post(123), new JsonSerializerOptions { IgnoreReadOnlyProperties = true })!.AsObject();
        legacy.Remove("SiteId");
        legacy.Remove("SourcePage");
        var content = new JsonArray(legacy).ToJsonString();
        await File.WriteAllTextAsync(StorePath, content, Token);

        var store = new FavoriteStore(StorePath);
        var original = (await store.ListAsync(Token)).Single();
        original.SiteId.ShouldBe("https://nozomi.la/");
        original.PostUrl.ShouldBe(new Uri("https://nozomi.la/post/123.html"));
        original.MediaItems.ShouldBe(Post(123).MediaItems);
        original.Tags.ShouldBe(Post(123).Tags);
        (await File.ReadAllTextAsync(StorePath, Token)).ShouldBe(content);

        await store.ToggleAsync(Post(123) with { SiteId = "https://safebooru.org/" }, Token);
        var reloaded = await new FavoriteStore(StorePath).ListAsync(Token);
        reloaded.Count.ShouldBe(2);
        reloaded.Single(post => post.SiteId == "https://nozomi.la/").MediaItems.ShouldBe(original.MediaItems);
    }

    [Fact]
    public async Task Viewmodel_marks_only_the_selected_site_and_refreshes_replaced_identity()
    {
        var store = new FavoriteStore(StorePath);
        var nozomi = Post(123);
        var other = Post(123) with { SiteId = "https://safebooru.org/" };
        await store.ToggleAsync(nozomi, Token);
        using var client = new NozomiClient();
        var model = new MainViewModel(client, LocalizationService.Instance, store);
        await model.SwitchFavoritesAsync(true);

        model.ShowPreview(other);
        model.IsSelectedFavorite.ShouldBeFalse();
        model.Rows.SelectMany(row => row.Tiles).ShouldAllBe(tile => !tile.IsSelected);
        model.ShowPreview(nozomi);
        model.IsSelectedFavorite.ShouldBeTrue();

        await store.ToggleAsync(nozomi, Token);
        await store.ToggleAsync(other, Token);
        await model.RefreshFavoritesAsync(force: true);
        model.HasSelection.ShouldBeFalse();
        model.Rows.SelectMany(row => row.Tiles).Single().Post.SiteId.ShouldBe(other.SiteId);
        model.ShowPreview(other);
        model.IsSelectedFavorite.ShouldBeTrue();
        await model.ToggleFavoriteAsync();
        model.Rows.ShouldBeEmpty();
        (await store.ListAsync(Token)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("https://nozomi.la/", "https://cdn.invalid/photo.webp", "webp", false, null, "nozomi-123.webp")]
    [InlineData("https://safebooru.org/", "https://cdn.invalid/download/123", "png", false, null, "safebooru.org-123.png")]
    [InlineData("https://other.example/", "https://cdn.invalid/file.php?id=123", ".JPG", false, 2, "other.example-123-2.jpg")]
    [InlineData("https://other.example/", "https://cdn.invalid/file.aspx", "webm", true, null, "other.example-123.webm")]
    [InlineData("https://other.example/", "https://cdn.invalid/preview.jpg", "mp4", true, null, "other.example-123.mp4")]
    [InlineData("https://other.example/", "https://cdn.invalid/file.php", "../../exe", false, null, "other.example-123.bin")]
    [InlineData("https://user:password@other.example:8443/", "https://cdn.invalid/image.PNG", "png", false, null, "other.example-123.png")]
    public void Favorite_download_names_use_safe_site_prefix_and_media_extension(string site, string mediaUrl,
        string extension, bool isVideo, int? mediaNumber, string expected)
    {
        var uri = new Uri(mediaUrl);
        var media = new NozomiMedia(uri, uri, uri, isVideo, 100, 100, extension);
        var post = new NozomiPost(123, [media], []) { SiteId = site };
        var method = typeof(MainView).GetMethod("DownloadFileName", BindingFlags.NonPublic | BindingFlags.Static)!;

        var name = (string)method.Invoke(null, [post, media, mediaNumber])!;

        name.ShouldBe(expected);
        name.IndexOfAny(Path.GetInvalidFileNameChars()).ShouldBe(-1);
    }

    [Fact]
    public async Task Export_round_trip_merges_by_site_and_id_without_replacing_existing_snapshots()
    {
        var store = new FavoriteStore(StorePath);
        await store.ToggleAsync(Post(1), Token);
        var source = new FavoriteStore(Path.Combine(_directory, "source.json"));
        var other = Post(1) with { SiteId = "https://safebooru.org/" };
        await source.ToggleAsync(Post(1) with { Tags = ["changed"] }, Token);
        await source.ToggleAsync(other, Token);
        await source.ToggleAsync(Post(2), Token);
        using var stream = new MemoryStream();
        (await source.ExportAsync(stream, Token)).ShouldBe(3);
        stream.Position = 0;

        var result = await store.ImportAsync(stream, Token);

        result.AddedCount.ShouldBe(2);
        result.Posts.Count.ShouldBe(3);
        result.Posts.Single(post => post.SiteId == "https://nozomi.la/" && post.Id == 1).Tags
            .ShouldBe(new[] { "landscape", "day" });
        stream.Position = 0;
        (await store.ImportAsync(stream, Token)).AddedCount.ShouldBe(0);
        (await new FavoriteStore(StorePath).ListAsync(Token)).Count.ShouldBe(3);
    }

    [Fact]
    public void Export_identifies_the_internal_favorites_file_and_lock_as_reserved()
    {
        var store = new FavoriteStore(StorePath);
        store.IsStoragePath(StorePath).ShouldBeTrue();
        store.IsStoragePath(StorePath + ".lock").ShouldBeTrue();
        store.IsStoragePath(Path.Combine(_directory, "child", "..", "favorites.json")).ShouldBeTrue();
        store.IsStoragePath(Path.Combine(_directory, "backup.json")).ShouldBeFalse();
    }

    [Fact]
    public async Task Duplicates_in_import_are_added_once()
    {
        var store = new FavoriteStore(StorePath);
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new[] { Post(1), Post(1) }));

        var result = await store.ImportAsync(stream, Token);

        result.AddedCount.ShouldBe(1);
        (await store.ListAsync(Token)).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("invalid json")]
    [InlineData("null")]
    [InlineData("[null]")]
    public async Task Invalid_import_does_not_change_existing_favorites(string content)
    {
        var store = new FavoriteStore(StorePath);
        await store.ToggleAsync(Post(1), Token);
        var before = await File.ReadAllTextAsync(StorePath, Token);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));

        await Should.ThrowAsync<InvalidDataException>(() => store.ImportAsync(stream, Token));

        (await File.ReadAllTextAsync(StorePath, Token)).ShouldBe(before);
    }

    [Fact]
    public async Task Invalid_post_after_a_valid_post_does_not_partially_import()
    {
        var store = new FavoriteStore(StorePath);
        await store.ToggleAsync(Post(1), Token);
        var before = await File.ReadAllTextAsync(StorePath, Token);
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            Post(2), new NozomiPost(3, [], [])
        }, new JsonSerializerOptions { IgnoreReadOnlyProperties = true }));

        await Should.ThrowAsync<InvalidDataException>(() => store.ImportAsync(stream, Token));

        (await File.ReadAllTextAsync(StorePath, Token)).ShouldBe(before);
    }

    private static NozomiPost Post(uint id)
    {
        var image = new Uri($"https://fixture.invalid/{id}.webp");
        var video = new Uri($"https://fixture.invalid/{id}.webm");
        return new NozomiPost(id,
            [new NozomiMedia(image, image, image, false, 640, 480, "webp"),
             new NozomiMedia(image, image, video, true, 1280, 720, "webm")], ["landscape", "day"]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
