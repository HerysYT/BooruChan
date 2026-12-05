using System;
using System.IO;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class SearchLibraryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BooruChan-Searches-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(_directory, "search-library.json");

    [Fact]
    public async Task Saved_searches_and_history_are_scoped_and_survive_restart()
    {
        using var client = new NozomiClient();
        var model = Model(client);
        await model.RecordSearchAsync("one", "round_glasses -bara");
        model.IsSearchHistoryEnabled.ShouldBeFalse();
        model.GetRecentSearches("one").ShouldBeEmpty();
        await model.ToggleSavedSearchAsync("one", "round_glasses -bara");
        await model.ToggleSavedSearchAsync("two", "landscape");
        await model.SetSearchHistoryEnabledAsync(true);
        await model.RecordSearchAsync("one", "round_glasses -bara");
        await model.RecordSearchAsync("one", "landscape");
        await model.RecordSearchAsync("one", " round_glasses -bara ");
        await model.RecordSearchAsync("two", "portrait");
        var restarted = Model(client);
        await restarted.InitializeSearchLibraryAsync();
        restarted.IsSearchHistoryEnabled.ShouldBeTrue();
        restarted.GetSavedSearches("one").ShouldBe(["round_glasses -bara"]);
        restarted.GetSavedSearches("two").ShouldBe(["landscape"]);
        restarted.GetRecentSearches("one").ShouldBe(["round_glasses -bara", "landscape"]);
        restarted.GetRecentSearches("two").ShouldBe(["portrait"]);
        await restarted.SetSearchHistoryEnabledAsync(false);
        await restarted.RecordSearchAsync("one", "ignored");
        restarted.GetRecentSearches("one").ShouldBe(["round_glasses -bara", "landscape"]);
        await restarted.ClearSearchHistoryAsync();
        restarted.GetRecentSearches("one").ShouldBeEmpty();
        restarted.GetRecentSearches("two").ShouldBeEmpty();
        restarted.GetSavedSearches("one").ShouldBe(["round_glasses -bara"]);
        Directory.GetFiles(_directory, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public async Task Recent_queries_are_bounded_and_saved_toggle_is_durable()
    {
        using var client = new NozomiClient();
        var model = Model(client);
        await model.SetSearchHistoryEnabledAsync(true);
        for (var index = 0; index < 52; index++)
            await model.RecordSearchAsync("one", "tag_" + index);
        model.GetRecentSearches("one").Count.ShouldBe(50);
        model.GetRecentSearches("one")[0].ShouldBe("tag_51");
        model.GetRecentSearches("one")[49].ShouldBe("tag_2");
        await model.ToggleSavedSearchAsync("one", "landscape");
        await model.ToggleSavedSearchAsync("one", " landscape ");
        var restarted = Model(client);
        await restarted.InitializeSearchLibraryAsync();
        restarted.GetSavedSearches("one").ShouldBeEmpty();
    }

    [Fact]
    public async Task Concurrent_instances_preserve_unrelated_sites_and_invalid_queries_do_not_change_disk()
    {
        using var client = new NozomiClient();
        var one = Model(client);
        var two = Model(client);
        await Task.WhenAll(one.ToggleSavedSearchAsync("one", "landscape"),
            two.ToggleSavedSearchAsync("two", "portrait"));
        var state = await new SearchLibraryStore(StorePath).LoadAsync(TestContext.Current.CancellationToken);
        state.GetSaved("one").ShouldBe(["landscape"]);
        state.GetSaved("two").ShouldBe(["portrait"]);
        var bytes = await File.ReadAllBytesAsync(StorePath, TestContext.Current.CancellationToken);
        await Should.ThrowAsync<ArgumentException>(() => one.ToggleSavedSearchAsync("one", new string('a', 4097)));
        (await File.ReadAllBytesAsync(StorePath, TestContext.Current.CancellationToken)).ShouldBe(bytes);
        one.GetSavedSearches("one").ShouldBe(["landscape"]);
    }

    [Fact]
    public async Task Corrupt_or_future_library_is_preserved_when_a_change_is_requested()
    {
        using var client = new NozomiClient();
        Directory.CreateDirectory(_directory);
        foreach (var document in new[] { "broken", """{"Version":2,"Saved":{},"Recent":{}}""" })
        {
            await File.WriteAllTextAsync(StorePath, document, TestContext.Current.CancellationToken);
            await Should.ThrowAsync<InvalidDataException>(() => Model(client).ToggleSavedSearchAsync("one", "landscape"));
            (await File.ReadAllTextAsync(StorePath, TestContext.Current.CancellationToken)).ShouldBe(document);
        }
    }

    private MainViewModel Model(NozomiClient client) =>
        new(client, LocalizationService.Instance, searchLibrary: new SearchLibraryStore(StorePath));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
