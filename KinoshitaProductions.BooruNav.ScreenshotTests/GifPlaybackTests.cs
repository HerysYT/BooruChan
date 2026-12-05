using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Gallery;
using SkiaSharp;
using Xunit;

namespace KinoshitaProductions.BooruNav.ScreenshotTests;

public class GifPlaybackTests
{
    // Two 24x24 frames, red then blue, with a 150 ms delay per frame.
    private const string AnimatedGif = "R0lGODlhGAAYAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQADwAAACwAAAAAGAAYAAAIKQABCBxIsKDBgwgTKlzIsKHDhxAjSpxIsaLFixgzatzIsaPHjyBDPgwIACH5BAEPAAEALAAAAAAYABgAgQAA/wAAAAAAAAAAAAgpAAEIHEiwoMGDCBMqXMiwocOHECNKnEixosWLGDNq3Mixo8ePIEM+DAgAOw==";

    [AvaloniaFact]
    public async Task Preview_animates_gif_from_a_url_without_an_extension()
    {
        using var transport = new GifResponse();
        using var client = new HttpClient(transport);
        using var loader = new ImageLoader(client);
        var view = new RemoteImage(loader)
        {
            DecodeSize = 16,
            Request = new ImageRequest(new Uri("https://example.test/image/1"), null, 24, 24, AnimateGif: true)
        };
        var window = new Window { Width = 160, Height = 120, Content = view };
        window.Show();
        try
        {
            var colors = new HashSet<SKColor>();
            var timer = Stopwatch.StartNew();
            var token = TestContext.Current.CancellationToken;
            while (timer.Elapsed < TimeSpan.FromSeconds(4) && colors.Count < 2)
            {
                await Task.Delay(25, token);
                using var frame = window.CaptureRenderedFrame();
                if (frame is null)
                    continue;

                using var encoded = new MemoryStream();
                frame.Save(encoded);
                encoded.Position = 0;
                using var pixels = SKBitmap.Decode(encoded);
                var center = pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
                if (center == SKColors.Red || center == SKColors.Blue)
                    colors.Add(center);
            }

            Assert.Contains(SKColors.Red, colors);
            Assert.Contains(SKColors.Blue, colors);
            Assert.Equal(1, transport.Requests);

            view.Request = null;
            await Task.Delay(175, token);
            Assert.Null(Assert.IsType<Image>(view.Children[0]).Source);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class GifResponse : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(AnimatedGif))
            });
        }
    }
}
