using System.Reflection;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Views;
using NSubstitute;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class RepeatedManualDownloadTests
{
    [Fact]
    public async Task Android_manual_download_chooses_a_new_document_name_when_already_saved()
    {
        var folder = Substitute.For<IStorageFolder>();
        var existing = Substitute.For<IStorageFile>();
        existing.When(value => value.Dispose()).Do(_ => throw new IOException("Provider closed the document already."));
        folder.GetFileAsync("image.jpg").Returns(existing);
        folder.GetFileAsync("image (2).jpg").Returns(existing);
        folder.GetFileAsync("image (3).jpg").Returns((IStorageFile?)null);
        var method = PrivateMethod("NextAvailableDocumentNameAsync");

        var next = await (Task<string>)method.Invoke(null, [folder, "image.jpg"])!;

        next.ShouldBe("image (3).jpg");
        await folder.DidNotReceiveWithAnyArgs().CreateFileAsync(default!);
        await existing.DidNotReceive().DeleteAsync();
    }

    [Fact]
    public void Windows_manual_download_keeps_existing_file_and_chooses_a_new_name()
    {
        var directory = Directory.CreateTempSubdirectory("booruchan-repeat-");
        try
        {
            var original = Path.Combine(directory.FullName, "image.jpg");
            File.WriteAllText(original, "original");
            File.WriteAllText(Path.Combine(directory.FullName, "image (2).jpg"), "copy");

            var next = (string)PrivateMethod("NextAvailablePath").Invoke(null, [directory.FullName, "image.jpg"])!;

            next.ShouldBe(Path.Combine(directory.FullName, "image (3).jpg"));
            File.ReadAllText(original).ShouldBe("original");
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Document_provider_cleanup_failure_does_not_abort_download_completion()
    {
        var file = Substitute.For<IStorageFile>();
        file.When(value => value.Dispose()).Do(_ => throw new IOException("Provider closed the document already."));

        Should.NotThrow(() => PrivateMethod("DisposeDownloadItem").Invoke(null, [file]));

        file.Received(1).Dispose();
    }

    private static MethodInfo PrivateMethod(string name) =>
        typeof(MainView).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
}
