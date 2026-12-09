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

public sealed class DocumentDownloadTests
{
    private static readonly byte[] Bytes = [1, 2, 3, 4];

    [Fact]
    public async Task Document_provider_receives_original_bytes_without_a_local_destination_path()
    {
        using var output = new MemoryStream();
        var file = Substitute.For<IStorageFile>();
        file.OpenWriteAsync().Returns(output);
        var folder = Substitute.For<IStorageFolder>();
        folder.GetFileAsync(Arg.Any<string>()).Returns((IStorageFile?)null);
        folder.Path.Returns(new Uri("content://fixture/tree/downloads"));
        folder.CreateFileAsync(Arg.Any<string>()).Returns(file);
        using var http = new HttpClient(new ResponseHandler());

        (await SaveAsync(new MediaDownloader(http), folder)).ShouldBe(BulkDownloadOutcome.Saved);

        output.ToArray().ShouldBe(Bytes);
        await file.DidNotReceive().DeleteAsync();
    }

    [Fact]
    public async Task Invalid_network_response_creates_no_document()
    {
        var folder = Substitute.For<IStorageFolder>();
        folder.GetFileAsync(Arg.Any<string>()).Returns((IStorageFile?)null);
        using var http = new HttpClient(new ResponseHandler(invalid: true));

        await Should.ThrowAsync<InvalidDataException>(SaveAsync(new MediaDownloader(http), folder));

        await folder.DidNotReceiveWithAnyArgs().CreateFileAsync(default!);
    }

    [Fact]
    public async Task Provider_write_failure_deletes_the_incomplete_document()
    {
        var file = Substitute.For<IStorageFile>();
        file.OpenWriteAsync().Returns(new FailingWriteStream());
        var folder = Substitute.For<IStorageFolder>();
        folder.GetFileAsync(Arg.Any<string>()).Returns((IStorageFile?)null);
        folder.CreateFileAsync(Arg.Any<string>()).Returns(file);
        using var http = new HttpClient(new ResponseHandler());

        await Should.ThrowAsync<IOException>(SaveAsync(new MediaDownloader(http), folder));

        await file.Received(1).DeleteAsync();
    }

    [Fact]
    public async Task When_the_system_refuses_background_execution_the_download_can_proceed_in_the_app()
    {
        var service = Substitute.For<IBackgroundDownloadService>();
        service.StartAsync(Arg.Any<Action>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IBackgroundDownloadSession>(new InvalidOperationException("System denied background startup.")));
        var previous = App.BackgroundDownloads;
        App.BackgroundDownloads = service;
        try
        {
            using var cancellation = new CancellationTokenSource();
            var method = typeof(MainView).GetMethod("StartBackgroundDownloadAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var startup = (Task<IBackgroundDownloadSession?>)method.Invoke(null, [cancellation, null])!;
            (await startup).ShouldBeNull();
            cancellation.IsCancellationRequested.ShouldBeFalse();
        }
        finally
        {
            App.BackgroundDownloads = previous;
        }
    }

    private static Task<BulkDownloadOutcome> SaveAsync(MediaDownloader downloader, IStorageFolder folder)
    {
        var url = new Uri("https://fixture.invalid/video.webm");
        var media = new NozomiMedia(url, url, url, true, 1, 1, "webm") { HasOriginal = true };
        var item = new BulkMediaItem(new NozomiPost(1, [media], []), media, null);
        var method = typeof(MainView).GetMethod("SaveBulkItemAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Task<BulkDownloadOutcome>)method.Invoke(null,
            [downloader, folder, null, item, TestContext.Current.CancellationToken])!;
    }

    private sealed class ResponseHandler(bool invalid = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new ByteArrayContent(Bytes);
            content.Headers.ContentType = new(invalid ? "text/html" : "video/webm");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class FailingWriteStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("Document provider refused the write."));
    }
}
