using System;
using System.Collections.Generic;
using System.Linq;

namespace KinoshitaProductions.BooruNav.Boorus;

public enum BooruEngine { Nozomi, Dapi, Danbooru, Hitomi, Nhentai }

public sealed record BooruSite(string Name, Uri BaseUri, BooruEngine Engine, string? UserId = null, string? ApiKey = null)
{
    public string Id => BaseUri.AbsoluteUri;
    public ContentRating Rating { get; init; } = ContentRating.All;
    public ContentRatingFilter? VisibleRatings { get; init; }
    public override string ToString() => Name;

    public static BooruSite Safebooru { get; } = new("Safebooru", new Uri("https://safebooru.org/"), BooruEngine.Dapi);
    public static BooruSite Gelbooru { get; } = new("Gelbooru", new Uri("https://gelbooru.com/"), BooruEngine.Dapi);
    public static BooruSite Nozomi { get; } = new("Nozomi.la", new Uri("https://nozomi.la/"), BooruEngine.Nozomi);
    public static BooruSite Hitomi { get; } = new("Hitomi.la", new Uri("https://hitomi.la/"), BooruEngine.Hitomi);
    public static BooruSite Nhentai { get; } = new("nhentai.net", new Uri("https://nhentai.net/"), BooruEngine.Nhentai);
    public static IReadOnlyList<BooruSite> Defaults { get; } = Array.AsReadOnly(new[] { Safebooru, Gelbooru });

    public static bool IsDefault(string id) => Defaults.Any(site => site.Id == id);

    public static bool TryParseBaseUri(string input, out Uri uri)
    {
        var text = input.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var candidate) || candidate.Scheme != Uri.UriSchemeHttps ||
            candidate.HostNameType is UriHostNameType.Unknown || !string.IsNullOrEmpty(candidate.UserInfo) ||
            !string.IsNullOrEmpty(candidate.Query) || !string.IsNullOrEmpty(candidate.Fragment))
        {
            uri = null!;
            return false;
        }
        uri = new Uri(candidate.AbsoluteUri.TrimEnd('/') + '/');
        if (candidate.IsDefaultPort && candidate.AbsolutePath == "/")
        {
            if (candidate.Host is "hitomi.la" or "www.hitomi.la")
                uri = Hitomi.BaseUri;
            else if (candidate.Host is "nhentai.net" or "www.nhentai.net")
                uri = Nhentai.BaseUri;
        }
        return true;
    }
}
