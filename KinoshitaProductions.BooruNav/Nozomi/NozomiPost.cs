using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using KinoshitaProductions.BooruNav.Boorus;

namespace KinoshitaProductions.BooruNav.Nozomi;

public sealed record NozomiMedia(Uri ThumbnailUrl, Uri PreviewUrl, Uri MediaUrl,
    bool IsVideo, int Width, int Height, string Extension)
{
    // Missing on older favorites. Refresh their metadata before trusting the download URL.
    public bool? HasOriginal { get; init; }

    public VideoPreview? VideoPreview { get; init; }
}

public sealed record VideoPreview(Uri Url, int Width, int Height);

public sealed record NozomiPost(uint Id, IReadOnlyList<NozomiMedia> MediaItems, IReadOnlyList<string> Tags)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsAlbumDetails { get; init; }
    public string SiteId { get; init; } = "https://nozomi.la/";
    public Uri? SourcePage { get; init; }
    // Album name from gallery sites such as Hitomi.la; names the download folder.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }
    public ContentRating Rating { get; init; } = ContentRating.Unknown;
    public IReadOnlyDictionary<string, TagCategory> TagCategories { get; init; } = new Dictionary<string, TagCategory>();
    public Uri ThumbnailUrl => MediaItems[0].ThumbnailUrl;
    public Uri PreviewUrl => MediaItems[0].PreviewUrl;
    public Uri MediaUrl => MediaItems[0].MediaUrl;
    public Uri PostUrl => SourcePage ?? new($"https://nozomi.la/post/{Id}.html");
    public bool IsVideo => MediaItems[0].IsVideo;
    public int Width => MediaItems[0].Width;
    public int Height => MediaItems[0].Height;
}

public sealed record NozomiPage(IReadOnlyList<NozomiPost> Posts, int NextOffset, bool HasMore, int? TotalCount);
