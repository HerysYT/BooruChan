using Avalonia.Media;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;

namespace KinoshitaProductions.BooruNav.ViewModels;

public sealed record PostTagViewModel(string Name, TagCategory Category)
{
    public string? CategoryLabel => Category == TagCategory.Unknown ? null :
        LocalizationService.Instance.Get("Gallery_TagCategory" + Category);

    public IBrush Foreground => Category switch
    {
        TagCategory.Artist => ArtistBrush,
        TagCategory.Metadata => MetadataBrush,
        TagCategory.Copyright => CopyrightBrush,
        TagCategory.Character => CharacterBrush,
        TagCategory.General => GeneralBrush,
        _ => UnknownBrush
    };

    private static readonly IBrush ArtistBrush = new SolidColorBrush(Color.Parse("#FF9999")).ToImmutable();
    private static readonly IBrush MetadataBrush = new SolidColorBrush(Color.Parse("#FFD18A")).ToImmutable();
    private static readonly IBrush CopyrightBrush = new SolidColorBrush(Color.Parse("#C8ADFF")).ToImmutable();
    private static readonly IBrush CharacterBrush = new SolidColorBrush(Color.Parse("#98DDA4")).ToImmutable();
    private static readonly IBrush GeneralBrush = new SolidColorBrush(Color.Parse("#9BCBFF")).ToImmutable();
    private static readonly IBrush UnknownBrush = new SolidColorBrush(Color.Parse("#C5C5D1")).ToImmutable();
}
