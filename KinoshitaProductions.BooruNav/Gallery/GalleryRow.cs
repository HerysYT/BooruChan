using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.Gallery;

public sealed class GalleryRow(int columns)
{
    public int Columns { get; } = columns;
    public ObservableCollection<GalleryTile> Tiles { get; } = new();
}

public sealed partial class GalleryTile(NozomiPost post) : ObservableObject
{
    public NozomiPost Post { get; } = post;
    public ImageRequest Image { get; } = new(post.ThumbnailUrl, post.PreviewUrl);
    public bool HasVideo { get; } = post.IsVideo;

    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isBulkSelected;
}
