using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty] private bool _isBulkSelecting;
    private readonly HashSet<GalleryTile> _bulkSelection = new();

    public int BulkSelectedCount => _bulkSelection.Count;
    public bool HasBulkSelection => BulkSelectedCount > 0;
    public IReadOnlyList<NozomiPost> BulkSelectedPosts => _bulkSelection.Select(tile => tile.Post).Where(post => !IsPostBlocked(post)).ToArray();

    public void ToggleBulkSelection()
    {
        if (IsBulkSelecting)
            ClearBulkSelection();
        else
        {
            ClosePreview();
            IsBulkSelecting = true;
        }
    }

    public void ToggleBulkPost(GalleryTile tile)
    {
        if (IsPostBlocked(tile.Post)) return;
        if (_bulkSelection.Remove(tile))
            tile.IsBulkSelected = false;
        else
        {
            _bulkSelection.Add(tile);
            tile.IsBulkSelected = true;
        }
        NotifyBulkSelection();
    }

    public void SelectAllBulkPosts()
    {
        if (!IsBulkSelecting)
            ToggleBulkSelection();
        foreach (var tile in VisibleTiles)
        {
            _bulkSelection.Add(tile);
            tile.IsBulkSelected = true;
        }
        NotifyBulkSelection();
    }

    public void ClearBulkSelection()
    {
        foreach (var tile in _bulkSelection)
            tile.IsBulkSelected = false;
        _bulkSelection.Clear();
        IsBulkSelecting = false;
        NotifyBulkSelection();
    }

    private void NotifyBulkSelection()
    {
        OnPropertyChanged(nameof(BulkSelectedCount));
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectedPosts));
    }
}
