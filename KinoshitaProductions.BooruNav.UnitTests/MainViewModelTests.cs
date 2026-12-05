using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public class MainViewModelTests
{
    [Fact]
    public void Preview_survives_gallery_reflow_and_resets_on_post_change()
    {
        using var client = new NozomiClient();
        var model = new MainViewModel(client, LocalizationService.Instance);
        var imageUri = new Uri("https://fixture.invalid/image.webp");
        var videoUri = new Uri("https://fixture.invalid/video.webm");
        var image = new NozomiMedia(imageUri, imageUri, imageUri, false, 640, 480, "png");
        var video = new NozomiMedia(imageUri, imageUri, videoUri, true, 640, 480, "webm");
        var original = new NozomiPost(123, [image, video], []);
        var next = new NozomiPost(124, [image], []);

        model.ShowPreview(original);
        model.NextMediaCommand.Execute(null);
        model.SetColumns(3);

        model.SelectedPost.ShouldBeSameAs(original);
        model.SelectedMedia.ShouldBeSameAs(video);
        model.HasPreviousMedia.ShouldBeTrue();
        model.HasNextMedia.ShouldBeFalse();

        model.ShowPreview(next);
        model.SelectedMedia.ShouldBeSameAs(image);
        model.HasMultipleMedia.ShouldBeFalse();
        model.ClosePreviewCommand.Execute(null);
        model.SelectedPreview.ShouldBeNull();
    }
}
