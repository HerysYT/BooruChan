using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly NozomiClient _client;
    private readonly ILocalizationService _text;
    private readonly List<GalleryTile> _tiles = new();
    private readonly List<GalleryTile> _visibleSearchTiles = new();
    private readonly List<GalleryTile> _visibleFavoriteTiles = new();
    private readonly HashSet<uint> _seen = new();
    private CancellationTokenSource? _request;
    private string _activeQuery = "";
    private string _searchStatus;
    private int _nextOffset;
    private int _pagesWithoutNewPosts;
    private int _mediaIndex;
    private int _selectedTileIndex = -1;
    private GalleryTile? _selectedTile;

    public MainViewModel(NozomiClient client, ILocalizationService text, FavoriteStore? favorites = null,
        RemoteBooruClient? remote = null, BooruCatalogStore? catalog = null, TagBlockStore? tagBlocks = null,
        SearchLibraryStore? searchLibrary = null, VideoPreferencesStore? videoPreferences = null,
        GallerySessionStore? gallerySession = null)
    {
        _client = client;
        _text = text;
        _favorites = favorites;
        _remote = remote;
        _catalog = catalog;
        _tagBlockStore = tagBlocks;
        _searchLibraryStore = searchLibrary;
        _videoPreferences = videoPreferences;
        _gallerySessionStore = gallerySession;
        _activeSite = remote is null ? BooruSite.Nozomi : BooruSite.Safebooru;
        _status = _searchStatus = _text.Get("Gallery_Ready");
    }

    public ObservableCollection<GalleryRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public int Columns { get; private set; } = 4;
    [ObservableProperty] private string? _query = "";
    [ObservableProperty] private string _status;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _pageScanPaused;
    [ObservableProperty] private NozomiPost? _selectedPost;
    [ObservableProperty] private NozomiMedia? _selectedMedia;

    public bool ShowGalleryProgress => IsFavoritesView ? IsLoadingFavorites : IsLoading;
    public bool CanShowMore => HasMore && !IsFavoritesView && AspectFilter != GalleryAspectFilter.None;
    public bool HasMediaDetails => SelectedMedia is { Width: > 0, Height: > 0 };
    public string? MediaDetails => SelectedMedia is { } media ? $"{media.Width} × {media.Height}" : null;
    public int MediaNumber => _mediaIndex + 1;

    partial void OnHasMoreChanged(bool value) => OnPropertyChanged(nameof(CanShowMore));

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowGalleryProgress));

    public bool HasSelection => SelectedPost is not null;
    public string? SelectedSourceName => SelectedPost is { } post
        ? Sites.FirstOrDefault(site => site.Id == post.SiteId)?.Name ?? post.PostUrl.Host : null;
    public IReadOnlyList<string>? SelectedTags => SelectedPost?.Tags;
    public bool HasPreviousPost => _selectedTileIndex > 0;
    public bool HasNextPost => _selectedTileIndex >= 0 && _selectedTileIndex + 1 < VisibleTiles.Count;
    public bool HasMultipleMedia => SelectedPost?.MediaItems.Count > 1;
    public string MediaPosition => $"{_mediaIndex + 1} / {SelectedPost?.MediaItems.Count ?? 0}";
    public bool HasPreviousMedia => _mediaIndex > 0;
    public bool HasNextMedia => _mediaIndex + 1 < SelectedPost?.MediaItems.Count;
    public bool CanPlayVideo => SelectedMedia?.IsVideo == true &&
        (VideoPlayback.IsAvailable || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS());
    public bool CanOpenImage => SelectedPost is { NeedsAlbumDetails: false } && SelectedMedia is { IsVideo: false };
    public ImageRequest? SelectedPreview
    {
        get
        {
            if (SelectedMedia is not { } media)
                return null;
            var isGif = !media.IsVideo && (media.Extension.TrimStart('.').Equals("gif", StringComparison.OrdinalIgnoreCase) ||
                media.MediaUrl.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase));
            return new ImageRequest(isGif ? media.MediaUrl : media.PreviewUrl, media.ThumbnailUrl,
                media.Width, media.Height, AnimateGif: !media.IsVideo);
        }
    }

    public Task SearchAsync() => SearchCoreAsync(null);

    private async Task SearchCoreAsync(GallerySession? saved)
    {
        ClearBulkSelection();
        CancelPending();
        _activeQuery = Query?.Trim() ?? "";
        BeginGallerySession(saved);
        _nextOffset = saved?.PageOffset ?? 0;
        _firstOffset = _nextOffset;
        _previousPageNeedsAction = false;
        NotifyPreviousPageState();
        _pagesWithoutNewPosts = 0;
        PageScanPaused = false;
        _tiles.Clear();
        _visibleSearchTiles.Clear();
        _seen.Clear();
        if (!IsFavoritesView)
            RebuildRows();
        ClosePreview();
        if (SupportsRatings && ContentRatings.GetSelection(ActiveSite) == ContentRatingFilter.None)
        {
            HasMore = false;
            LoadFailed = false;
            RequiresCredentials = false;
            SetSearchStatus(_text.Get("Gallery_RatingsEmpty"));
            return;
        }
        HasMore = true;
        if (AspectFilter == GalleryAspectFilter.None)
        {
            LoadFailed = false;
            RequiresCredentials = false;
            UpdateSearchResultsStatus();
            return;
        }
        await LoadNextAsync();
    }

    public async Task LoadNextAsync()
    {
        if (!CanShowMore || _request is not null)
            return;

        using var request = new CancellationTokenSource();
        _request = request;
        if (PageScanPaused)
        {
            _pagesWithoutNewPosts = 0;
            PageScanPaused = false;
        }
        IsLoading = true;
        LoadFailed = false;
        RequiresCredentials = false;
        SetSearchStatus(_text.Get("Gallery_LoadingPosts"));

        try
        {
            await InitializeTagBlocksAsync();
            if (_request != request) return;
            var site = ActiveSite;
            var ratings = ContentRatings.GetSelection(site);
            var limit = _tiles.Count == 0 && SupportsRatings && ratings != ContentRatings.Available(site) ? 3 : 1;
            var offset = _nextOffset;
            var page = site.Engine == BooruEngine.Nozomi
                ? await _client.SearchAsync(_activeQuery, offset, _activeQuery.Length > 0 ? 64 : offset == 0 ? 30 : 48, request.Token)
                : await (_remote ?? throw new InvalidOperationException()).SearchAsync(site, _activeQuery, offset, 30, ratings, request.Token);
            for (var checkedPages = 1; checkedPages < limit && _request == request && page.Posts.Count == 0 &&
                page.HasMore && page.NextOffset > offset; checkedPages++)
            {
                offset = page.NextOffset;
                page = await _remote!.SearchAsync(site, _activeQuery, offset, 30, ratings, request.Token);
            }
            if (_request != request)
                return;

            var loadedCount = _visibleSearchTiles.Count;
            foreach (var post in page.Posts)
            {
                if (_seen.Add(post.Id))
                {
                    _postPageOffsets[post.Id] = offset;
                    AddTile(new GalleryTile(post) { IsFavorite = _favoriteIds.Contains((post.SiteId, post.Id)) });
                }
            }
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasNextPost));

            HasMore = page.HasMore && page.NextOffset > offset;
            _pagesWithoutNewPosts = _visibleSearchTiles.Count == loadedCount ? _pagesWithoutNewPosts + 1 : 0;
            PageScanPaused = HasMore && _pagesWithoutNewPosts >= 3;
            _nextOffset = page.NextOffset;
            UpdateSearchResultsStatus();
        }
        catch (BooruAuthenticationException)
        {
            if (_request == request)
            {
                RequiresCredentials = true;
                HasMore = false;
                SetSearchStatus(string.Format(_text.CurrentLanguage, _text.Get("Booru_SignInRequired"), ActiveSite.Name));
            }
        }
        catch (Exception ex)
        {
            if (_request == request)
            {
                Trace.TraceWarning("Unable to load booru posts: {0}", ex.GetType().Name);
                LoadFailed = true;
                SetSearchStatus(_text.Get("Gallery_SearchFailed"));
            }
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                IsLoading = false;
            }
        }
    }

    private void SetSearchStatus(string status)
    {
        _searchStatus = status;
        if (!IsFavoritesView)
            Status = status;
    }

    public void CancelPending()
    {
        var previous = _request;
        _request = null;
        previous?.Cancel();
        IsLoading = false;
    }

    public void SetColumns(int columns)
    {
        if (Columns == columns)
            return;

        Columns = columns;
        RebuildRows();
    }

    private void RebuildRows()
    {
        _visibleSearchTiles.Clear();
        _visibleSearchTiles.AddRange(_tiles.Where(tile => !IsPostBlocked(tile.Post) && MatchesAspect(tile.Post)));
        _visibleFavoriteTiles.Clear();
        _visibleFavoriteTiles.AddRange(_favoriteTiles.Where(tile => !IsPostBlocked(tile.Post)));
        var tiles = VisibleTiles;
        Rows.Clear();
        for (int index = 0; index < tiles.Count; index += Columns)
        {
            var row = new GalleryRow(Columns);
            for (int tileIndex = index; tileIndex < Math.Min(index + Columns, tiles.Count); tileIndex++)
                row.Tiles.Add(tiles[tileIndex]);
            Rows.Add(row);
        }
        OnPropertyChanged(nameof(IsEmpty));
        UpdateSelectedTile();
    }

    private void AddTile(GalleryTile tile)
    {
        UpdateTileDownloadState(tile);
        _tiles.Add(tile);
        if (IsPostBlocked(tile.Post) || !MatchesAspect(tile.Post)) return;
        _visibleSearchTiles.Add(tile);
        if (IsFavoritesView) return;
        if (Rows.Count == 0 || Rows[^1].Tiles.Count == Columns)
            Rows.Add(new GalleryRow(Columns));
        Rows[^1].Tiles.Add(tile);
    }

    public void ShowPreview(NozomiPost post)
    {
        if (IsPostBlocked(post)) return;
        CancelAlbumLoading();
        ApplyPreview(post);
        if (post.NeedsAlbumDetails)
            _ = LoadSelectedAlbumAsync();
    }

    private void ApplyPreview(NozomiPost post)
    {
        RememberDownloadableAlbum(post);
        SelectedPost = post;
        UpdateSelectedTags();
        UpdateSelectedTile();
        SelectMedia(0);
    }

    public int? MovePost(int direction)
    {
        if (_selectedTileIndex < 0)
            return null;

        var index = _selectedTileIndex + direction;
        var tiles = VisibleTiles;
        if (index < 0 || index >= tiles.Count)
            return null;

        ShowPreview(tiles[index].Post);
        return index;
    }

    [RelayCommand]
    private void ClosePreview()
    {
        CancelAlbumLoading();
        SelectedPost = null;
        UpdateSelectedTags();
        UpdateSelectedTile();
        SelectMedia(0);
    }

    private List<GalleryTile> VisibleTiles => IsFavoritesView ? _visibleFavoriteTiles : _visibleSearchTiles;

    private void UpdateSelectedTile()
    {
        if (_selectedTile is not null)
            _selectedTile.IsSelected = false;
        var tiles = VisibleTiles;
        _selectedTileIndex = SelectedPost is { } post
            ? tiles.FindIndex(tile => tile.Post.Id == post.Id && tile.Post.SiteId == post.SiteId) : -1;
        _selectedTile = _selectedTileIndex >= 0 ? tiles[_selectedTileIndex] : null;
        if (_selectedTile is not null)
            _selectedTile.IsSelected = true;
        OnPropertyChanged(nameof(HasPreviousPost));
        OnPropertyChanged(nameof(HasNextPost));
    }

    [RelayCommand]
    private void PreviousMedia()
    {
        if (HasPreviousMedia)
            SelectMedia(_mediaIndex - 1);
    }

    [RelayCommand]
    private void NextMedia()
    {
        if (HasNextMedia)
            SelectMedia(_mediaIndex + 1);
    }

    private void SelectMedia(int index)
    {
        _mediaIndex = index;
        SelectedMedia = SelectedPost?.MediaItems.ElementAtOrDefault(index);
        NotifySelectedDownloadState();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedSourceName));
        OnPropertyChanged(nameof(SelectedTags));
        OnPropertyChanged(nameof(SelectedPreview));
        OnPropertyChanged(nameof(HasMultipleMedia));
        OnPropertyChanged(nameof(MediaPosition));
        OnPropertyChanged(nameof(HasPreviousMedia));
        OnPropertyChanged(nameof(HasNextMedia));
        OnPropertyChanged(nameof(CanPlayVideo));
        OnPropertyChanged(nameof(CanOpenImage));
        OnPropertyChanged(nameof(HasMediaDetails));
        OnPropertyChanged(nameof(MediaDetails));
        NotifyFavoriteSelection();
    }
}
