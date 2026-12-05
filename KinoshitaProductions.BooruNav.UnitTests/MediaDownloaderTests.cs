using System.Net;
using System.Net.Http.Headers;
using KinoshitaProductions.BooruNav.Media;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class MediaDownloaderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BooruNav-download-tests", Guid.NewGuid().ToString("N"));
    private static readonly Uri Source = new("https://fixture.invalid/original.webm");
    private static readonly byte[] Original = [9, 8, 7];
    private static readonly byte[] Download = Enumerable.Range(0, 31).Select(number => (byte)number).ToArray();

    public MediaDownloaderTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task Successful_download_replaces_original_with_exact_bytes_and_reports_progress()
    {
        var destination = CreateOriginal();
        var progress = new List<double?>();
        using var client = Client(() => Response(Download.Length));
        client.DefaultRequestHeaders.Referrer = new Uri("https://nozomi.la/");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BooruNav/1.0");

        await new MediaDownloader(client).DownloadAsync(Source, destination,
            new InlineProgress(progress.Add), TestContext.Current.CancellationToken);

        File.ReadAllBytes(destination).ShouldBe(Download);
        progress.First().ShouldBe(0);
        progress.Last().ShouldBe(1);
        progress.ShouldAllBe(value => value >= 0 && value <= 1);
        progress.ShouldBe(progress.Order());
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Unknown_length_stream_reports_indeterminate_until_complete()
    {
        var destination = CreateOriginal();
        var progress = new List<double?>();
        using var client = Client(() => Response(null));

        await new MediaDownloader(client).DownloadAsync(Source, destination,
            new InlineProgress(progress.Add), TestContext.Current.CancellationToken);

        File.ReadAllBytes(destination).ShouldBe(Download);
        progress.SkipLast(1).ShouldAllBe(value => value == null);
        progress.Last().ShouldBe(1);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Cached_original_is_saved_without_a_network_request_and_leaves_stream_owned_by_caller()
    {
        var destination = CreateOriginal();
        using var client = Client(() => throw new InvalidOperationException("Cache hit must not contact the server."));
        using var cached = new MemoryStream(Download, writable: false);
        var progress = new List<double?>();

        await new MediaDownloader(client).SaveCachedAsync(cached, destination,
            new InlineProgress(progress.Add), TestContext.Current.CancellationToken);

        File.ReadAllBytes(destination).ShouldBe(Download);
        cached.CanRead.ShouldBeTrue();
        progress.First().ShouldBe(0);
        progress.Last().ShouldBe(1);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Cancelling_cached_save_keeps_existing_destination()
    {
        var destination = CreateOriginal();
        using var client = Client(() => throw new InvalidOperationException("Unexpected HTTP request."));
        using var cached = new MemoryStream(Download, writable: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new InlineProgress(value => { if (value == 1) cancellation.Cancel(); });

        await Should.ThrowAsync<OperationCanceledException>(() => new MediaDownloader(client)
            .SaveCachedAsync(cached, destination, progress, cancellation.Token));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Cached_save_without_overwrite_keeps_existing_destination()
    {
        var destination = CreateOriginal();
        using var client = Client(() => throw new InvalidOperationException("Unexpected HTTP request."));
        using var cached = new MemoryStream(Download, writable: false);

        await Should.ThrowAsync<IOException>(() => new MediaDownloader(client)
            .SaveCachedAsync(cached, destination, cancellationToken: TestContext.Current.CancellationToken, overwrite: false));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Http_error_keeps_original_and_does_not_save_error_body(HttpStatusCode status)
    {
        var destination = CreateOriginal();
        using var client = Client(() => new HttpResponseMessage(status) { Content = new StringContent("error page") });

        await Should.ThrowAsync<HttpRequestException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Theory]
    [InlineData(3, typeof(InvalidDataException))]
    [InlineData(100, typeof(IncompleteDownloadException))]
    public async Task Mismatched_content_length_keeps_original(int declaredLength, Type expectedError)
    {
        var destination = CreateOriginal();
        using var client = Client(() => Response(declaredLength));

        var error = await Record.ExceptionAsync(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        error.ShouldNotBeNull().GetType().ShouldBe(expectedError);
        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Empty_response_keeps_existing_media()
    {
        var destination = CreateOriginal();
        using var client = Client(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
        });
        await Should.ThrowAsync<IncompleteDownloadException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));
        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Cancellation_after_receiving_bytes_keeps_original_and_deletes_partial_file()
    {
        var destination = CreateOriginal();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var client = Client(() => Response(Download.Length));
        var progress = new InlineProgress(value => { if (value > 0) cancellation.Cancel(); });

        await Should.ThrowAsync<OperationCanceledException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, progress, cancellation.Token));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Interrupted_stream_keeps_original_and_deletes_partial_file()
    {
        var destination = CreateOriginal();
        using var client = Client(() => Response(null, failAfterFirstRead: true));

        await Should.ThrowAsync<IOException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Stream_close_failure_happens_before_replacing_original()
    {
        var destination = CreateOriginal();
        using var client = Client(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new FragmentedStream(Download, false, failOnClose: true))
        });

        await Should.ThrowAsync<IOException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Unexpected_partial_response_is_rejected_before_writing()
    {
        var destination = CreateOriginal();
        using var client = Client(() =>
        {
            var response = Response(Download.Length);
            response.StatusCode = HttpStatusCode.PartialContent;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, Download.Length - 1, 100);
            return response;
        });

        await Should.ThrowAsync<IncompleteDownloadException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Http_throttle_preserves_server_retry_delay()
    {
        var destination = CreateOriginal();
        using var client = Client(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(9));
            return response;
        });

        var error = await Should.ThrowAsync<DownloadHttpException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));
        error.RetryAfter.ShouldBe(TimeSpan.FromSeconds(9));
        error.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Successful_http_error_page_is_not_saved_as_media()
    {
        var destination = CreateOriginal();
        using var client = Client(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>Service error</html>", System.Text.Encoding.UTF8, "text/html")
        });
        await Should.ThrowAsync<InvalidDataException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));
        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Failed_destination_replace_does_not_leave_partial_file()
    {
        var destination = Path.Combine(_directory, "existing-folder");
        Directory.CreateDirectory(destination);
        using var client = Client(() => Response(Download.Length));

        var exception = await Record.ExceptionAsync(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken));

        (exception is IOException or UnauthorizedAccessException).ShouldBeTrue();
        Directory.Exists(destination).ShouldBeTrue();
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Failing_completion_observer_keeps_original()
    {
        var destination = CreateOriginal();
        using var client = Client(() => Response(null));
        var progress = new InlineProgress(value => { if (value == 1) throw new InvalidOperationException("observer failure"); });

        await Should.ThrowAsync<InvalidOperationException>(() => new MediaDownloader(client)
            .DownloadAsync(Source, destination, progress, TestContext.Current.CancellationToken));

        File.ReadAllBytes(destination).ShouldBe(Original);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Encoded_response_does_not_compare_wire_length_with_decoded_stream()
    {
        var destination = CreateOriginal();
        using var client = Client(() =>
        {
            var response = Response(3);
            response.Content.Headers.ContentEncoding.Add("gzip");
            return response;
        });

        await new MediaDownloader(client).DownloadAsync(Source, destination,
            cancellationToken: TestContext.Current.CancellationToken);

        File.ReadAllBytes(destination).ShouldBe(Download);
        AssertNoPartialFiles();
    }

    [Fact]
    public async Task Concurrent_downloads_use_independent_temporary_files()
    {
        var destination = CreateOriginal();
        using var client = Client(() => Response(Download.Length));

        for (var round = 0; round < 20; round++)
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => new MediaDownloader(client)
                .DownloadAsync(Source, destination, cancellationToken: TestContext.Current.CancellationToken)));
        }

        File.ReadAllBytes(destination).ShouldBe(Download);
        AssertNoPartialFiles();
    }

    private string CreateOriginal()
    {
        var destination = Path.Combine(_directory, "original.webm");
        File.WriteAllBytes(destination, Original);
        return destination;
    }

    private void AssertNoPartialFiles() => Directory.GetFiles(_directory, "*.part").ShouldBeEmpty();

    private static HttpClient Client(Func<HttpResponseMessage> response) => new(new FixtureHandler(response));

    private static HttpResponseMessage Response(long? length, bool failAfterFirstRead = false)
    {
        var content = new StreamContent(new FragmentedStream(Download, failAfterFirstRead));
        content.Headers.ContentLength = length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class FixtureHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Method.ShouldBe(HttpMethod.Get);
            request.RequestUri.ShouldBe(Source);
            request.Headers.Range.ShouldBeNull();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(response());
        }
    }

    private sealed class InlineProgress(Action<double?> report) : IProgress<double?>
    {
        public void Report(double? value) => report(value);
    }

    private sealed class FragmentedStream(byte[] bytes, bool failAfterFirstRead, bool failOnClose = false) : Stream
    {
        private int _position;
        private bool _closed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (failAfterFirstRead && _position > 0) throw new IOException("connection interrupted");
            var count = Math.Min(5, Math.Min(buffer.Length, bytes.Length - _position));
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (_closed) return;
            _closed = true;
            if (failOnClose) throw new IOException("stream close failed");
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
