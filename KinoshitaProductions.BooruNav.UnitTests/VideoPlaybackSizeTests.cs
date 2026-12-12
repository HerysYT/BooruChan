using KinoshitaProductions.BooruNav.Media;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class VideoPlaybackSizeTests
{
    [Theory]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(2160, 3840, 1080, 1920)]
    [InlineData(2560, 1080, 1920, 810)]
    [InlineData(2160, 2160, 1080, 1080)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(640, 360, 640, 360)]
    public void Playback_size_respects_the_source_shape_and_does_not_upscale(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        VideoPlaybackSize.NeedsReduction(width, height)
            .ShouldBe(width != expectedWidth || height != expectedHeight);
        VideoPlaybackSize.Fit1080(width, height).ShouldBe((expectedWidth, expectedHeight));
    }

    [Fact]
    public void Unknown_dimensions_are_not_treated_as_oversized()
    {
        VideoPlaybackSize.NeedsReduction(0, 2160).ShouldBeFalse();
        VideoPlaybackSize.NeedsReduction(3840, 0).ShouldBeFalse();
    }
}
