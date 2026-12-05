using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    private readonly TagBlockStore? _tagBlockStore;
    private readonly SemaphoreSlim _tagBlocksGate = new(1);
    private volatile TagBlockState _tagBlockState = TagBlockState.Empty;
    private volatile bool _tagBlocksInitialized;
    [ObservableProperty] private bool _isSavingTagBlocks;

    public int ActiveBlockedTagCount => _tagBlockState.CountFor(ActiveSite.Id);
    public bool HasActiveBlockedTags => ActiveBlockedTagCount > 0;
    public IReadOnlyList<string> GetBlockedTags(string? siteId = null) => _tagBlockState.GetTags(siteId);
    public IReadOnlyList<TagRule> GetTagRules(string? siteId = null) => _tagBlockState.GetRules(siteId);
    public bool IsPostBlocked(NozomiPost post) =>
        (_tagBlockStore is not null && !_tagBlocksInitialized) || _tagBlockState.IsBlocked(post);

    public async Task InitializeTagBlocksAsync()
    {
        if (_tagBlocksInitialized) return;
        await _tagBlocksGate.WaitAsync();
        try
        {
            if (_tagBlocksInitialized) return;
            var state = _tagBlockStore is null ? TagBlockState.Empty : await _tagBlockStore.LoadAsync();
            _tagBlockState = state;
            _tagBlocksInitialized = true;
            ApplyTagBlocks();
        }
        catch
        {
            ActionMessage = _text.Get("TagBlocks_ReadFailed");
            throw;
        }
        finally { _tagBlocksGate.Release(); }
    }

    public Task SaveBlockedTagsAsync(string globalTags, string siteId, string siteTags)
    {
        var requested = TagBlockState.Empty.With(globalTags, siteId, siteTags);
        return SaveTagRulesAsync(requested.GetRules(), siteId, requested.GetRules(siteId));
    }

    public async Task SaveTagRulesAsync(IReadOnlyList<TagRule> global, string siteId, IReadOnlyList<TagRule> siteRules)
    {
        // Snapshot before waiting; only publish the new filter after durable saving succeeds.
        var requested = TagBlockState.Empty.With(global, siteId, siteRules);
        await _tagBlocksGate.WaitAsync();
        IsSavingTagBlocks = true;
        try
        {
            var state = _tagBlockStore is null
                ? _tagBlockState.With(requested.GetRules(), siteId, requested.GetRules(siteId))
                : await _tagBlockStore.SaveRulesAsync(requested.GetRules(), siteId, requested.GetRules(siteId));
            _tagBlockState = state;
            _tagBlocksInitialized = true;
            ApplyTagBlocks();
        }
        finally
        {
            IsSavingTagBlocks = false;
            _tagBlocksGate.Release();
        }
    }

    private void NotifyTagBlocks()
    {
        OnPropertyChanged(nameof(ActiveBlockedTagCount));
        OnPropertyChanged(nameof(HasActiveBlockedTags));
    }

    private void ApplyTagBlocks()
    {
        var previousSearchCount = _visibleSearchTiles.Count;
        foreach (var tile in _bulkSelection.Where(tile => IsPostBlocked(tile.Post)).ToArray())
        {
            tile.IsBulkSelected = false;
            _bulkSelection.Remove(tile);
        }
        NotifyBulkSelection();
        if (SelectedPost is { } post && IsPostBlocked(post)) ClosePreview();
        else UpdateSelectedTile();
        RebuildRows();
        NotifyTagBlocks();
        if (IsFavoritesView) Status = FavoriteStatus();
        else if (!IsLoading && _visibleSearchTiles.Count != previousSearchCount)
        {
            var count = VisibleTiles.Count;
            SetSearchStatus(count == 0 ? _text.Get(HasMore ? "Gallery_NoPostsOnPage" : "Gallery_Empty")
                : string.Format(_text.CurrentLanguage, _text.Get("Gallery_PostsLoaded"), count));
        }
    }
}
