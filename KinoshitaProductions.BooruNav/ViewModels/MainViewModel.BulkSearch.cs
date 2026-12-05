using System.Collections.Generic;
using System.Threading;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Media;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    internal IAsyncEnumerable<BulkMediaItem> EnumerateBulkSearch(BooruSite site, string query, CancellationToken token,
        DownloadRetry? retry = null)
    {
        var ratings = ContentRatings.GetSelection(site);
        return BulkMediaDownload.FromSearch((cursor, cancellation) => site.Engine == BooruEngine.Nozomi
            ? _client.SearchForDownloadAsync(query, cursor, 48, cancellation)
            : _remote!.SearchAsync(site, query, cursor, 60, ratings, cancellation), token, retry);
    }
}
