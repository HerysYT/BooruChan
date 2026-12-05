using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

public sealed class MediaRefererHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri)
            request.Headers.Referrer ??= For(uri);
        return base.SendAsync(request, cancellationToken);
    }

    public static Uri For(Uri uri)
    {
        if (uri.Host.EndsWith(".gold-usergeneratedcontent.net", StringComparison.OrdinalIgnoreCase))
            return new Uri("https://nozomi.la/");
        if (uri.Host.EndsWith(".gelbooru.com", StringComparison.OrdinalIgnoreCase))
            return new Uri("https://gelbooru.com/");
        if (uri.Host.EndsWith(".safebooru.org", StringComparison.OrdinalIgnoreCase))
            return new Uri("https://safebooru.org/");
        if (uri.Host.EndsWith(".donmai.us", StringComparison.OrdinalIgnoreCase))
            return new Uri("https://danbooru.donmai.us/");
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + '/');
    }
}
