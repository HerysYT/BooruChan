using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Gallery;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UiTests;

public sealed class ImageLoadingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Uri Thumbnail = new("https://fixture.invalid/thumbnail.webp");

    [AvaloniaFact]
    public async Task Concurrent_controls_share_download_but_own_their_bitmaps_and_cancellation()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ImageHandler(async (_, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = loader.LoadAsync(Thumbnail, 0, 0, 360, true, cancelled.Token);
        await WaitForAsync(() => handler.Count == 1);
        var second = loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => first);

        release.SetResult();
        using var bitmap = await second.WaitAsync(TimeSpan.FromSeconds(5), Token);
        using var cached = await loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        cached.ShouldNotBeSameAs(bitmap);
        handler.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task Prefetch_and_visible_control_share_the_same_download_and_cache()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ImageHandler(async (_, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var prefetch = loader.PrefetchThumbnailAsync(Thumbnail, cancelled.Token);
        await WaitForAsync(() => handler.Count == 1);
        var visible = loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => prefetch);
        release.SetResult();

        using var bitmap = await visible.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await loader.PrefetchThumbnailAsync(Thumbnail, Token);
        using var cached = await loader.LoadCachedThumbnailAsync(Thumbnail, Token);
        cached.ShouldNotBeNull();
        handler.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task Full_preview_does_not_inherit_a_concurrent_thumbnail_download_limit()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] data = new byte[2 * 1024 * 1024 + 1];
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jqioAAAAASUVORK5CYII=")
            .CopyTo(data, 0);
        using var handler = new ImageHandler(async (_, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var thumbnail = loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        var preview = loader.LoadAsync(Thumbnail, 0, 0, 1080, false, Token);
        try
        {
            await WaitForAsync(() => handler.Count == 2);
        }
        finally
        {
            release.TrySetResult();
        }
        await Should.ThrowAsync<InvalidDataException>(() => thumbnail);
        using var bitmap = await preview;
        handler.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task Cancelling_the_last_waiter_stops_transport_and_allows_a_fresh_request()
    {
        var transportCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ImageHandler(async (call, _, token) =>
        {
            if (call == 1)
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException)
                {
                    transportCancelled.TrySetResult();
                    throw;
                }
            }
            return ImageResponse();
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loading = loader.LoadAsync(Thumbnail, 0, 0, 360, true, cancelled.Token);
        await WaitForAsync(() => handler.Count == 1);
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => loading);
        await transportCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        using var bitmap = await loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        handler.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task One_prefetch_leaves_five_download_slots_for_visible_images()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ImageHandler(async (_, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var prefetch = loader.PrefetchThumbnailAsync(Thumbnail, Token);
        await WaitForAsync(() => handler.Count == 1);
        await loader.PrefetchThumbnailAsync(new Uri("https://fixture.invalid/skipped"), Token);
        handler.Count.ShouldBe(1);
        var visible = Enumerable.Range(0, 5).Select(index => loader.LoadAsync(
            new Uri($"https://fixture.invalid/visible-{index}"), 0, 0, 360, true, Token)).ToArray();
        try
        {
            await WaitForAsync(() => handler.Count == 6);
        }
        finally
        {
            release.TrySetResult();
        }
        foreach (var bitmap in await Task.WhenAll(visible))
            bitmap.Dispose();
        await prefetch;
        handler.Count.ShouldBe(6);
    }

    [AvaloniaFact]
    public async Task Reopening_last_preview_avoids_a_second_http_request()
    {
        using var handler = new ImageHandler((_, _, _) => Task.FromResult(ImageResponse()));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var other = new Uri("https://fixture.invalid/another-image.webp");
        using var first = await loader.LoadAsync(Thumbnail, 0, 0, 1080, false, Token);
        using var second = await loader.LoadAsync(Thumbnail, 0, 0, 720, false, Token);
        handler.Count.ShouldBe(1);
        ReferenceEquals(first, second).ShouldBeFalse();

        using var different = await loader.LoadAsync(other, 0, 0, 1080, false, Token);
        using var previous = await loader.LoadAsync(Thumbnail, 0, 0, 1080, false, Token);
        handler.Count.ShouldBe(3);
    }

    [AvaloniaFact]
    public async Task Partial_preview_is_rejected_even_when_the_image_can_be_decoded()
    {
        using var handler = new ImageHandler((_, _, _) =>
        {
            var response = ImageResponse();
            response.StatusCode = HttpStatusCode.PartialContent;
            return Task.FromResult(response);
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        await Should.ThrowAsync<InvalidDataException>(() => loader.LoadAsync(Thumbnail, 0, 0, 1080, false, Token));
        handler.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task Full_preview_starts_while_all_thumbnail_slots_are_occupied()
    {
        var releaseThumbnails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ImageHandler(async (_, uri, token) =>
        {
            if (uri.AbsolutePath.StartsWith("/thumbnail-", StringComparison.Ordinal))
                await releaseThumbnails.Task.WaitAsync(token);
            return ImageResponse();
        });
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var thumbnails = Enumerable.Range(0, 6).Select(index => loader.LoadAsync(
            new Uri($"https://fixture.invalid/thumbnail-{index}"), 0, 0, 360, true, Token)).ToArray();
        try
        {
            await WaitForAsync(() => handler.Count == 6);
            using var preview = await loader.LoadAsync(new Uri("https://fixture.invalid/full-preview"),
                0, 0, 1080, false, Token).WaitAsync(TimeSpan.FromSeconds(5), Token);

            handler.Count.ShouldBe(7);
            thumbnails.ShouldAllBe(task => !task.IsCompleted);
        }
        finally
        {
            releaseThumbnails.TrySetResult();
            foreach (var bitmap in await Task.WhenAll(thumbnails))
                bitmap.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Transient_http_status_is_retried(int status)
    {
        using var handler = new ImageHandler((call, _, _) => Task.FromResult(call == 1
            ? new HttpResponseMessage((HttpStatusCode)status) : ImageResponse()));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        using var bitmap = await loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        handler.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task Transport_error_is_retried_and_persistent_failure_is_bounded()
    {
        using var handler = new ImageHandler((_, _, _) => throw new HttpRequestException("fixture transport failure"));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        await Should.ThrowAsync<HttpRequestException>(() => loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token));
        handler.Count.ShouldBe(3);
    }

    [AvaloniaFact]
    public async Task Prefetch_absorbs_missing_and_oversized_media_without_poisoning_the_cache()
    {
        using var handler = new ImageHandler((call, _, _) => Task.FromResult(call switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.NotFound),
            2 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2 * 1024 * 1024 + 1]) },
            _ => ImageResponse()
        }));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        await loader.PrefetchThumbnailAsync(Thumbnail, Token);
        await loader.PrefetchThumbnailAsync(Thumbnail, Token);
        using var absent = await loader.LoadCachedThumbnailAsync(Thumbnail, Token);
        absent.ShouldBeNull();
        using var visible = await loader.LoadAsync(Thumbnail, 0, 0, 360, true, Token);
        handler.Count.ShouldBe(3);
    }

    [AvaloniaFact]
    public async Task Retry_button_recovers_the_same_request_and_does_not_click_the_parent_tile()
    {
        using var handler = new ImageHandler((call, _, _) => Task.FromResult(call == 1
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : ImageResponse()));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var remote = new RemoteImage(loader) { IsThumbnail = true };
        int tileClicks = 0;
        var tile = new Button { Content = remote };
        tile.Click += (_, _) => tileClicks++;
        var window = new Window { Content = tile };
        window.Show();
        try
        {
            remote.Request = new ImageRequest(Thumbnail);
            var retry = remote.Children.OfType<Button>().Single();
            await WaitForAsync(() => retry.IsVisible);
            retry.Focusable.ShouldBeTrue();
            AutomationProperties.GetName(retry).ShouldNotBeNullOrWhiteSpace();
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var image = remote.Children.OfType<Image>().Single();
            await WaitForAsync(() => image.Source is not null);
            retry.IsVisible.ShouldBeFalse();
            tileClicks.ShouldBe(0);
            handler.Count.ShouldBe(2);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Successfully_loaded_fallback_does_not_show_a_retry_over_the_image(bool thumbnail)
    {
        var fallback = new Uri("https://fixture.invalid/fallback.webp");
        using var handler = new ImageHandler((_, uri, _) => Task.FromResult(uri == Thumbnail
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : ImageResponse()));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        var remote = new RemoteImage(loader) { IsThumbnail = thumbnail };
        var window = new Window { Content = remote };
        window.Show();
        try
        {
            remote.Request = new ImageRequest(Thumbnail, fallback);
            var image = remote.Children.OfType<Image>().Single();
            await WaitForAsync(() => image.Source is not null);

            remote.Children.OfType<Button>().Single().IsVisible.ShouldBeFalse();
            remote.Children.OfType<TextBlock>().Single().Text.ShouldBeNullOrEmpty();
            handler.Count.ShouldBe(2);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Failed_primary_keeps_a_cached_preview_without_a_retry_overlay()
    {
        var primaryResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallback = new Uri("https://fixture.invalid/cached-fallback.webp");
        using var handler = new ImageHandler((_, uri, token) => uri == Thumbnail
            ? primaryResponse.Task.WaitAsync(token) : Task.FromResult(ImageResponse()));
        using var loader = new ImageLoader(new HttpClient(handler, false));
        using var cached = await loader.LoadAsync(fallback, 0, 0, 360, true, Token);
        var remote = new RemoteImage(loader);
        var window = new Window { Content = remote };
        window.Show();
        try
        {
            remote.Request = new ImageRequest(Thumbnail, fallback);
            var image = remote.Children.OfType<Image>().Single();
            await WaitForAsync(() => image.Source is not null);
            primaryResponse.SetResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            await WaitForAsync(() => primaryResponse.Task.IsCompleted && handler.Count == 2);
            // Let the primary failure reach the control after its cached preview is visible.
            await Task.Delay(50, Token);

            image.Source.ShouldNotBeNull();
            remote.Children.OfType<Button>().Single().IsVisible.ShouldBeFalse();
            remote.Children.OfType<TextBlock>().Single().Text.ShouldBeNullOrEmpty();
        }
        finally
        {
            primaryResponse.TrySetResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            window.Close();
        }
    }

    private static HttpResponseMessage ImageResponse() => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jqioAAAAASUVORK5CYII="))
    };

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!predicate())
            await Task.Delay(10, timeout.Token);
    }

    private sealed class ImageHandler(Func<int, Uri, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            response(Interlocked.Increment(ref _count), request.RequestUri!, token);
    }
}
