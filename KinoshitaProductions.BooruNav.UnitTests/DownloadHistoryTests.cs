using KinoshitaProductions.BooruNav.Media;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public class DownloadHistoryTests
{
    [Fact]
    public async Task History_survives_restart_and_clear_and_stores_only_the_filename()
    {
        var directory = Directory.CreateTempSubdirectory("booruchan-download-history-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            var history = new DownloadHistoryStore(path);
            var entry = new DownloadHistoryEntry(DateTimeOffset.UtcNow, "Safebooru",
                Path.Combine(directory.FullName, "image.jpg"), false, DownloadHistoryOutcome.Succeeded, 1, 0, 0);
            await history.AppendAsync(entry);
            await history.AppendAsync(entry with { FileName = null, IsBulk = true, Outcome = DownloadHistoryOutcome.Failed, Failed = 1 });

            var reopened = new DownloadHistoryStore(path);
            var recent = await reopened.ReadAsync();
            recent.Count.ShouldBe(2);
            recent[0].Outcome.ShouldBe(DownloadHistoryOutcome.Failed);
            recent[0].Failed.ShouldBe(1);
            recent[1].FileName.ShouldBe("image.jpg");
            (await File.ReadAllTextAsync(path)).ShouldNotContain(directory.Name);
            await reopened.ClearAsync();
            (await history.ReadAsync()).ShouldBeEmpty();
        }
        finally { directory.Delete(recursive: true); }
    }
}
