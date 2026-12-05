using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Boorus;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    private readonly SearchLibraryStore? _searchLibraryStore;
    private readonly SemaphoreSlim _searchLibraryGate = new(1);
    private SearchLibraryState _searchLibraryState = SearchLibraryState.Empty;
    [ObservableProperty] private bool _isSearchLibraryInitialized;
    [ObservableProperty] private bool _isSavingSearchLibrary;
    [ObservableProperty] private int _searchLibraryVersion;

    public bool IsSearchHistoryEnabled => _searchLibraryState.HistoryEnabled;
    public bool HasSearchHistory => _searchLibraryState.HasHistory;
    public IReadOnlyList<string> GetSavedSearches(string siteId) => _searchLibraryState.GetSaved(siteId);
    public IReadOnlyList<string> GetRecentSearches(string siteId) => _searchLibraryState.GetRecent(siteId);

    public async Task InitializeSearchLibraryAsync()
    {
        if (IsSearchLibraryInitialized) return;
        await _searchLibraryGate.WaitAsync();
        try
        {
            if (IsSearchLibraryInitialized) return;
            _searchLibraryState = _searchLibraryStore is null ? SearchLibraryState.Empty : await _searchLibraryStore.LoadAsync();
            IsSearchLibraryInitialized = true;
            NotifySearchLibrary();
        }
        finally { _searchLibraryGate.Release(); }
    }

    public Task ToggleSavedSearchAsync(string siteId, string query) =>
        ChangeSearchLibraryAsync(state => state.ToggleSaved(siteId, query));

    public Task SetSearchHistoryEnabledAsync(bool enabled) =>
        ChangeSearchLibraryAsync(state => state.SetHistoryEnabled(enabled));

    public Task RecordSearchAsync(string siteId, string query) =>
        ChangeSearchLibraryAsync(state => state.Record(siteId, query));

    public Task ClearSearchHistoryAsync() => ChangeSearchLibraryAsync(state => state.ClearHistory());

    private async Task ChangeSearchLibraryAsync(Func<SearchLibraryState, SearchLibraryState> update)
    {
        await InitializeSearchLibraryAsync();
        await _searchLibraryGate.WaitAsync();
        IsSavingSearchLibrary = true;
        try
        {
            var next = _searchLibraryStore is null
                ? update(_searchLibraryState)
                : await _searchLibraryStore.UpdateAsync(update);
            _searchLibraryState = next;
            NotifySearchLibrary();
        }
        finally
        {
            IsSavingSearchLibrary = false;
            _searchLibraryGate.Release();
        }
    }

    private void NotifySearchLibrary()
    {
        OnPropertyChanged(nameof(IsSearchHistoryEnabled));
        SearchLibraryVersion++;
    }
}
