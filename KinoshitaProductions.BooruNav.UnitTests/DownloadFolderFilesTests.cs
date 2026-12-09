using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class DownloadFolderFilesTests
{
    private static readonly Uri Image = new("https://images.example/post.webp");
    private static readonly NozomiMedia Media = new(Image, Image, Image, false, 800, 1000, "webp") { HasOriginal = true };
    private static readonly NozomiPost Post = new(72, [Media], []);

    [Fact]
    public async Task A_numbered_copy_counts_only_in_the_folder_that_contains_it()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Substitute.For<IStorageFolder>();
        var directory = Directory.CreateTempSubdirectory("booruchan-existing-");
        var copy = Path.Combine(directory.FullName, "nozomi-72 (2).webp");
        try
        {
            await File.WriteAllTextAsync(copy, "first copy", token);
            var snapshot = await DownloadFolderFiles.ReadAsync(folder, directory.FullName, token);
            snapshot.Contains(Post, Media, null).ShouldBeTrue();
            (await DownloadFileNames.FindExistingAsync(folder, directory.FullName, Post, Media, null, token, snapshot))
                .ShouldBe(Path.GetFileName(copy));

            File.Delete(copy);
            (await DownloadFileNames.FindExistingAsync(folder, directory.FullName, Post, Media, null, token, snapshot))
                .ShouldBeNull();
            (await DownloadFolderFiles.ReadAsync(folder, directory.FullName, token)).Contains(Post, Media, null)
                .ShouldBeFalse();
        }
        finally
        {
            File.Delete(copy);
            directory.Delete();
        }
    }

    [Fact]
    public void Source_and_page_names_keep_saved_media_distinct()
    {
        var files = new DownloadFolderFiles();
        var volumeA = Post with { SiteId = "https://custom.example/group-a/", MediaItems = [Media, Media] };
        var volumeB = volumeA with { SiteId = "https://custom.example/group-b/" };
        files.Add(DownloadFileNames.Canonical(volumeA, Media, 1));
        files.Add(DownloadFileNames.Legacy(volumeA, Media, 2));
        files.Contains(volumeA, Media, 1).ShouldBeTrue();
        files.Contains(volumeA, Media, 2).ShouldBeFalse();
        files.Contains(volumeB, Media, 1).ShouldBeFalse();
    }

    [Fact]
    public async Task Android_documents_use_the_actual_existing_file_even_if_dispose_fails()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Substitute.For<IStorageFolder>();
        var saved = Substitute.For<IStorageFile>();
        folder.GetFileAsync(Arg.Any<string>()).Returns((IStorageFile?)null);
        var legacy = DownloadFileNames.Legacy(Post, Media, null);
        saved.When(file => file.Dispose()).Do(_ => throw new IOException("The provider already closed this document."));
        folder.GetFileAsync(legacy).Returns(saved);

        var fileName = await DownloadFileNames.FindExistingAsync(folder, null, Post, Media, null, token);

        fileName.ShouldBe(legacy);
        await folder.DidNotReceiveWithAnyArgs().CreateFileAsync(default!);
    }
}
