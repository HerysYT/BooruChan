using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using KinoshitaProductions.BooruNav.Boorus;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public class MainViewModelTests
{
    [Fact]
    public void Preview_prioritizes_artists_then_metadata_and_sorts_remaining_tags_alphabetically()
    {
        using var client = new NozomiClient();
        var model = new MainViewModel(client, LocalizationService.Instance);
        var uri = new Uri("https://fixture.invalid/image.png");
        var media = new NozomiMedia(uri, uri, uri, false, 100, 100, "png");
        var post = new NozomiPost(1, [media], ["zeta", "sky", "alice", "work", "artist_z", "artist_a", "highres"])
        {
            TagCategories = new Dictionary<string, TagCategory>
            {
                ["artist_a"] = TagCategory.Artist, ["artist_z"] = TagCategory.Artist,
                ["highres"] = TagCategory.Metadata, ["work"] = TagCategory.Copyright,
                ["alice"] = TagCategory.Character, ["sky"] = TagCategory.General
            }
        };
        model.ShowPreview(post);
        model.SelectedTagItems.Select(tag => tag.Name).ShouldBe(["artist_a", "artist_z", "highres", "alice", "sky", "work", "zeta"]);
        model.SelectedTagItems.Single(tag => tag.Name == "zeta").Category.ShouldBe(TagCategory.Unknown);
        model.SelectedTagItems[0].Foreground.ShouldNotBe(model.SelectedTagItems[2].Foreground);
        model.ClosePreviewCommand.Execute(null);
        model.SelectedTagItems.ShouldBeEmpty();
    }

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
