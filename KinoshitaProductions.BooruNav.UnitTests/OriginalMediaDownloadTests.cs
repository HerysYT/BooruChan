using System.Net;
using System.Reflection;
using System.Text.Json;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.Views;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public class OriginalMediaDownloadTests
{
    [Fact]
    public async Task Download_uses_the_full_size_url_and_keeps_original_bytes()
    {
        using var handler = new OriginalHandler();
        using var http = new HttpClient(handler);
        var media = Media() with { HasOriginal = true };
        var directory = Directory.CreateTempSubdirectory("booruchan-original-");
        try
        {
            var path = Path.Combine(directory.FullName, "original.gif");
            await SaveAsync(new MediaDownloader(http), media, path);
            handler.Paths.ShouldBe(["/original.gif"]);
            (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(OriginalHandler.Bytes);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Unavailable_or_unverified_original_cannot_be_saved_as_a_preview(bool? hasOriginal)
    {
        using var handler = new OriginalHandler();
        using var http = new HttpClient(handler);
        var directory = Directory.CreateTempSubdirectory("booruchan-no-original-");
        try
        {
            var path = Path.Combine(directory.FullName, "original.gif");
            await Should.ThrowAsync<IOException>(SaveAsync(new MediaDownloader(http),
                Media() with { HasOriginal = hasOriginal }, path));
            handler.Paths.ShouldBeEmpty();
            Directory.GetFiles(directory.FullName).ShouldBeEmpty();
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Failed_original_does_not_download_preview_and_preserves_existing_file()
    {
        using var handler = new OriginalHandler(HttpStatusCode.NotFound);
        using var http = new HttpClient(handler);
        var directory = Directory.CreateTempSubdirectory("booruchan-failed-original-");
        try
        {
            var path = Path.Combine(directory.FullName, "original.gif");
            await File.WriteAllBytesAsync(path, [7, 8, 9], TestContext.Current.CancellationToken);
            await Should.ThrowAsync<HttpRequestException>(SaveAsync(new MediaDownloader(http),
                Media() with { HasOriginal = true }, path));
            handler.Paths.ShouldBe(["/original.gif"]);
            (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe([7, 8, 9]);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Legacy_favorite_media_requires_refresh_before_downloading()
    {
        var old = """
            {"ThumbnailUrl":"https://fixture.invalid/thumb.jpg","PreviewUrl":"https://fixture.invalid/sample.jpg",
            "MediaUrl":"https://fixture.invalid/sample.jpg","IsVideo":false,"Width":800,"Height":600,"Extension":"jpg"}
            """;
        JsonSerializer.Deserialize<NozomiMedia>(old).ShouldNotBeNull().HasOriginal.ShouldBeNull();
    }

    private static NozomiMedia Media() => new(new Uri("https://fixture.invalid/thumb.jpg"),
        new Uri("https://fixture.invalid/sample.jpg"), new Uri("https://fixture.invalid/original.gif"),
        false, 2400, 1600, "gif");

    private static Task SaveAsync(MediaDownloader downloader, NozomiMedia media, string path)
    {
        var save = typeof(MainView).GetMethod("SaveMediaFileAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (Task)save.Invoke(null, [downloader, media, path, null, TestContext.Current.CancellationToken, true])!;
    }

    private sealed class OriginalHandler(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public static readonly byte[] Bytes = [71, 73, 70, 56, 57, 97, 9, 8, 7, 6, 5];
        public List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(Bytes) };
            response.Content.Headers.ContentType = new("image/gif");
            return Task.FromResult(response);
        }
    }
}
