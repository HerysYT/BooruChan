using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private async void OnDownloadBulkSelected(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { } model || !model.HasBulkSelection)
            return;

        var posts = model.BulkSelectedPosts.ToArray();
        BulkSaveSelectedButton.Flyout?.Hide();
        int? total = posts.Any(post => post.NeedsAlbumDetails) ? null : posts.Sum(post => post.MediaItems.Count);
        await RunBulkDownloadAsync(model, (retry, token) => BulkMediaDownload.FromPosts(posts, token,
            (post, cancellation) => retry.ExecuteAsync(next => model.ResolveAlbumAsync(post, next), cancellation)),
            total, model.ActiveSite.Name);
    }

    private async void OnDownloadBulkTags(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { IsFavoritesView: false } model || _downloadCancellation is not null)
            return;

        var text = LocalizationService.Instance;
        var tags = (sender as Button)?.CommandParameter as string;
        var query = tags?.Trim() ?? "";
        BulkDownloadButton.Flyout?.Hide();
        if (query.Length == 0)
        {
            model.ActionMessage = text.Get("Bulk_TagsRequired");
            return;
        }

        var site = model.ActiveSite;
        if (ContentRatings.GetSelection(site) == ContentRatingFilter.None)
        {
            model.ActionMessage = text.Get("Bulk_NoRatings");
            return;
        }

        await RunBulkDownloadAsync(model, (retry, token) => model.EnumerateBulkSearch(site, query, token, retry),
            total: null, site.Name);
    }

    private async Task RunBulkDownloadAsync(MainViewModel model,
        Func<DownloadRetry, CancellationToken, IAsyncEnumerable<BulkMediaItem>> items, int? total, string siteName)
    {
        if (_downloadCancellation is not null)
            return;

        var text = LocalizationService.Instance;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage ||
            App.Services?.GetService<MediaDownloader>() is not { } downloader)
        {
            model.ActionMessage = text.Get("Bulk_PickUnavailable");
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        var summary = new BulkDownloadProgress();
        var sites = model.Sites.ToArray();
        DownloadHistoryOutcome? historyOutcome = null;
        string Describe(BulkDownloadProgress counts) => string.Format(text.CurrentLanguage, text.Get("Bulk_Summary"),
            counts.Saved, counts.Skipped, counts.Failed);

        try
        {
            using var folder = await GetDownloadFolderAsync(storage, forcePicker: !UsesDocumentDownloadFolder);
            if (folder is null) return;
            cancellation.Token.ThrowIfCancellationRequested();
            var localPath = UsesDocumentDownloadFolder ? null : folder.TryGetLocalPath();
            _downloadFolder = localPath;
            model.CanShowDownloadFolder = localPath is not null;
            model.DownloadProgress = 0;
            model.DownloadIndeterminate = total is null;
            model.IsDownloading = true;
            historyOutcome = DownloadHistoryOutcome.Failed;
            model.ActionMessage = text.Get("Bulk_Starting");
            using var background = await StartBackgroundDownloadAsync(cancellation);
            background?.Report(0, total);

            var progress = new Progress<BulkDownloadProgress>(counts =>
            {
                if (!ReferenceEquals(_downloadCancellation, cancellation))
                    return;
                summary = counts;
                model.ActionMessage = Describe(counts);
                var completed = counts.Saved + counts.Skipped + counts.Failed;
                background?.Report(completed, total);
                if (total > 0)
                    model.DownloadProgress = 100.0 * completed / total.Value;
            });
            var retry = new DownloadRetry();
            summary = await BulkMediaDownload.RunAsync(items(retry, cancellation.Token), async (item, token) =>
            {
                if (model.IsPostBlocked(item.Post)) return BulkDownloadOutcome.Skipped;
                var original = await ResolveOriginalMediaAsync(item.Post, item.Media, sites, token)
                    .ConfigureAwait(false);
                return await SaveBulkItemAsync(downloader, folder, localPath, item with { Media = original }, token)
                    .ConfigureAwait(false);
            }, progress, cancellation.Token, retry);
            model.ActionMessage = Describe(summary);
            historyOutcome = summary.Failed == 0 ? DownloadHistoryOutcome.Succeeded : DownloadHistoryOutcome.Failed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (historyOutcome is not null) historyOutcome = DownloadHistoryOutcome.Canceled;
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Bulk_Canceled"), Describe(summary));
        }
        catch (BooruAuthenticationException)
        {
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Bulk_Credentials"), siteName, Describe(summary));
        }
        catch (UnauthorizedAccessException)
        {
            model.ActionMessage = text.Get("Library_FolderAccessFailed");
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.TooManyRequests)
        {
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Bulk_RateLimited"), Describe(summary));
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Bulk download stopped: {0}", error.GetType().Name);
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Bulk_Interrupted"), Describe(summary));
        }
        finally
        {
            _downloadCancellation = null;
            model.IsDownloading = false;
            if (historyOutcome is { } outcome)
                await RecordDownloadHistoryAsync(new DownloadHistoryEntry(DateTimeOffset.UtcNow, siteName,
                    null, true, outcome, summary.Saved, summary.Skipped, summary.Failed));
        }
    }

    private static async Task<BulkDownloadOutcome> SaveBulkItemAsync(MediaDownloader downloader, IStorageFolder folder,
        string? localFolder, BulkMediaItem item, CancellationToken token)
    {
        if (item.Media.HasOriginal != true)
            throw new OriginalMediaUnavailableException();
        var name = DownloadFileName(item.Post, item.Media, item.MediaNumber);
        // Two custom catalogs can live under the same hostname and reuse numeric post IDs.
        if (!BooruSite.IsDefault(item.Post.SiteId))
            name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Post.SiteId)).AsSpan(0, 6)).ToLowerInvariant() + "-" + name;

        if (localFolder is not null)
        {
            var path = Path.Combine(localFolder, name);
            if (File.Exists(path))
                return BulkDownloadOutcome.Skipped;
            try
            {
                await SaveMediaFileAsync(downloader, item.Media, path, null, token, overwrite: false).ConfigureAwait(false);
                return BulkDownloadOutcome.Saved;
            }
            catch (IOException) when (File.Exists(path))
            {
                return BulkDownloadOutcome.Skipped;
            }
        }

        using var existing = await folder.GetFileAsync(name).ConfigureAwait(false);
        if (existing is not null)
            return BulkDownloadOutcome.Skipped;

        // A document provider can only open the final file after the original has been validated.
        var temporary = Path.Combine(Path.GetTempPath(), $"booruchan-{Guid.NewGuid():N}.bulk");
        try
        {
            await SaveMediaFileAsync(downloader, item.Media, temporary, null, token, overwrite: false).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using var duplicate = await folder.GetFileAsync(name).ConfigureAwait(false);
            if (duplicate is not null)
                return BulkDownloadOutcome.Skipped;
            using var file = await folder.CreateFileAsync(name).ConfigureAwait(false)
                ?? throw new IOException("The selected folder refused to create the file.");
            try
            {
                await using var input = File.OpenRead(temporary);
                await using var output = await file.OpenWriteAsync().ConfigureAwait(false);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            catch
            {
                try { await file.DeleteAsync().ConfigureAwait(false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
            return BulkDownloadOutcome.Saved;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
