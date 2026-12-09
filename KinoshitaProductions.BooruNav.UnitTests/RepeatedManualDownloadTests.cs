using System.Net;
using System.Reflection;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.Views;
using NSubstitute;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class RepeatedManualDownloadTests
{
    [Fact]
    public async Task Existing_Android_document_skips_transfer_and_does_not_create_a_numbered_copy()
    {
        var folder = Substitute.For<IStorageFolder>();
        var existing = Substitute.For<IStorageFile>();
        existing.When(value => value.Dispose()).Do(_ => throw new IOException("Provider already closed document."));
        folder.GetFileAsync("nozomi-123.jpg").Returns(existing);
        using var http = new HttpClient(new UnexpectedNetworkHandler());

        (await SaveAsync(new MediaDownloader(http), folder, null)).ShouldBe(BulkDownloadOutcome.Skipped);

        await folder.DidNotReceiveWithAnyArgs().CreateFileAsync(default!);
        await existing.DidNotReceive().DeleteAsync();
    }

    [Fact]
    public async Task Existing_Windows_file_skips_transfer_and_preserves_the_original()
    {
        var directory = Directory.CreateTempSubdirectory("booruchan-repeat-");
        try
        {
            var original = Path.Combine(directory.FullName, "nozomi-123.jpg");
            await File.WriteAllTextAsync(original, "original", TestContext.Current.CancellationToken);
            using var http = new HttpClient(new UnexpectedNetworkHandler());
            var folder = Substitute.For<IStorageFolder>();

            (await SaveAsync(new MediaDownloader(http), folder, directory.FullName)).ShouldBe(BulkDownloadOutcome.Skipped);

            (await File.ReadAllTextAsync(original, TestContext.Current.CancellationToken)).ShouldBe("original");
            directory.GetFiles().Length.ShouldBe(1);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Document_provider_cleanup_failure_does_not_abort_download_completion()
    {
        var file = Substitute.For<IStorageFile>();
        file.When(value => value.Dispose()).Do(_ => throw new IOException("Provider closed document."));
        Should.NotThrow(() => PrivateMethod("DisposeDownloadItem").Invoke(null, [file]));
        file.Received(1).Dispose();
    }

    private static Task<BulkDownloadOutcome> SaveAsync(MediaDownloader downloader, IStorageFolder folder, string? path)
    {
        var url = new Uri("https://fixture.invalid/image.jpg");
        var media = new NozomiMedia(url, url, url, false, 1, 1, "jpg") { HasOriginal = true };
        var item = new BulkMediaItem(new NozomiPost(123, [media], []), media, null);
        return (Task<BulkDownloadOutcome>)PrivateMethod("SaveBulkItemAsync").Invoke(null,
            [downloader, folder, path, item, TestContext.Current.CancellationToken])!;
    }

    private static MethodInfo PrivateMethod(string name) =>
        typeof(MainView).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    private sealed class UnexpectedNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Existing files must not be downloaded again.");
    }
}
