using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.Media;

public sealed record BulkMediaItem(NozomiPost Post, NozomiMedia Media, int? MediaNumber);
public readonly record struct BulkDownloadProgress(int Saved, int Skipped, int Failed);
public enum BulkDownloadOutcome { Saved, Skipped }

public static class BulkMediaDownload
{
    public static async IAsyncEnumerable<BulkMediaItem> FromPosts(IEnumerable<NozomiPost> posts,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(posts);
        await Task.CompletedTask;
        var seen = new HashSet<(string Site, uint Id)>();
        foreach (var item in ExpandPosts(posts, seen, cancellationToken))
            yield return item;
    }

    public static async IAsyncEnumerable<BulkMediaItem> FromSearch(
        Func<int, CancellationToken, Task<NozomiPage>> fetchPage,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, DownloadRetry? retry = null)
    {
        ArgumentNullException.ThrowIfNull(fetchPage);
        retry ??= new DownloadRetry();
        var seen = new HashSet<(string Site, uint Id)>();
        var offset = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await retry.ExecuteAsync(token => fetchPage(offset, token), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (page.HasMore && page.NextOffset <= offset)
                throw new InvalidDataException("O site não avançou para a próxima página. O lote foi interrompido.");

            var previousCount = seen.Count;
            foreach (var item in ExpandPosts(page.Posts, seen, cancellationToken))
                yield return item;

            if (!page.HasMore)
                yield break;
            if (page.Posts.Count > 0 && seen.Count == previousCount)
                throw new InvalidDataException("O site repetiu resultados anteriores. O lote foi interrompido.");
            offset = page.NextOffset;
        }
    }

    public static async Task<BulkDownloadProgress> RunAsync(IAsyncEnumerable<BulkMediaItem> items,
        Func<BulkMediaItem, CancellationToken, Task<BulkDownloadOutcome>> save,
        IProgress<BulkDownloadProgress>? progress, CancellationToken cancellationToken, DownloadRetry? retry = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(save);
        retry ??= new DownloadRetry();
        var sync = new object();
        var result = new BulkDownloadProgress();
        progress?.Report(result);
        await Parallel.ForEachAsync(items,
            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken },
            async (item, token) =>
            {
                BulkDownloadOutcome outcome = default;
                var failed = false;
                try
                {
                    token.ThrowIfCancellationRequested();
                    outcome = await retry.ExecuteAsync(cancellation => save(item, cancellation), token).ConfigureAwait(false);
                }
                catch (HttpRequestException error) when (!token.IsCancellationRequested && !retry.IsStopped &&
                    error.StatusCode != HttpStatusCode.TooManyRequests)
                {
                    failed = true;
                }
                catch (Exception error) when (!token.IsCancellationRequested && !retry.IsStopped &&
                    error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
                {
                    failed = true;
                }

                lock (sync)
                {
                    result = failed ? result with { Failed = result.Failed + 1 } : outcome switch
                    {
                        BulkDownloadOutcome.Saved => result with { Saved = result.Saved + 1 },
                        BulkDownloadOutcome.Skipped => result with { Skipped = result.Skipped + 1 },
                        _ => throw new InvalidOperationException("Resultado de download inválido.")
                    };
                    progress?.Report(result);
                }
            }).ConfigureAwait(false);
        return result;
    }

    private static IEnumerable<BulkMediaItem> ExpandPosts(IEnumerable<NozomiPost> posts,
        HashSet<(string Site, uint Id)> seen, CancellationToken token)
    {
        foreach (var post in posts)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add((post.SiteId, post.Id)))
                continue;
            for (var index = 0; index < post.MediaItems.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                yield return new BulkMediaItem(post, post.MediaItems[index],
                    post.MediaItems.Count > 1 ? index + 1 : null);
            }
        }
    }
}
