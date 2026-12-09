using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Gallery;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using Microsoft.Extensions.DependencyInjection;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private CancellationTokenSource? _downloadCancellation;
    private string? _downloadFolder;

    private async void OnDownloadClick(object? sender, RoutedEventArgs e) => await SaveSelectedAsync();

    private async void OnSaveAsClick(object? sender, RoutedEventArgs e) => await SaveSelectedAsync(chooseLocation: true);

    private void OnCancelDownload(object? sender, RoutedEventArgs e) => _downloadCancellation?.Cancel();

    private async Task SaveSelectedAsync(bool chooseLocation = false)
    {
        if (Gallery is not { } model || _downloadCancellation is not null)
            return;

        var text = LocalizationService.Instance;
        if (model.SelectedPost is not { } post || model.SelectedMedia is not { } media)
        {
            model.ActionMessage = text.Get("Library_SelectPost");
            return;
        }
        if (post.NeedsAlbumDetails)
            return;
        if (model.IsPostBlocked(post))
        {
            model.ActionMessage = text.Get("TagBlocks_PostBlocked");
            return;
        }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage ||
            App.Services?.GetService<MediaDownloader>() is not { } downloader)
        {
            model.ActionMessage = text.Get("Library_DownloadUnavailable");
            return;
        }

        var mediaNumber = model.HasMultipleMedia ? model.MediaNumber : (int?)null;
        var sites = model.Sites.ToArray();
        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        model.IsDownloading = true;
        model.DownloadIndeterminate = true;
        IStorageFile? chosen = null;
        IStorageFolder? mobileFolder = null;
        string? transferPath = null;
        var createdDocument = false;
        var documentSaved = false;
        DownloadHistoryOutcome? historyOutcome = null;
        var historyName = "";
        try
        {
            if (media.HasOriginal is null)
            {
                model.IsDownloading = true;
                model.DownloadIndeterminate = true;
                model.ActionMessage = text.Get("Library_Downloading");
            }
            media = await ResolveOriginalMediaAsync(post, media, sites, cancellation.Token);
            var fileName = DownloadFileName(post, media, mediaNumber);
            var extension = Path.GetExtension(fileName);
            historyName = fileName;
            var needsPicker = chooseLocation;
            string? path;
            if (UsesDocumentDownloadFolder && !chooseLocation)
            {
                mobileFolder = await GetDownloadFolderAsync(storage, chooseLocation);
                if (mobileFolder is null) return;
                // Android's public Downloads path does not grant write access. Use the picker grant.
                transferPath = Path.Combine(Path.GetTempPath(), $"booruchan-{Guid.NewGuid():N}{extension}");
                path = transferPath;
                needsPicker = true;
            }
            else
            {
                using var lastFolder = UsesDocumentDownloadFolder
                    ? await (App.Services?.GetService<DownloadFolderStore>()?.RestoreAsync(storage) ?? Task.FromResult<IStorageFolder?>(null))
                    : _downloadFolder is null ? null : await storage.TryGetFolderFromPathAsync(_downloadFolder);
                using var downloads = lastFolder is null && !UsesDocumentDownloadFolder
                    ? await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads) : null;
                var suggestedFolder = lastFolder ?? downloads;
                var localFolder = UsesDocumentDownloadFolder ? null : suggestedFolder?.TryGetLocalPath();
                needsPicker = chooseLocation || localFolder is null;
                if (needsPicker)
                {
                    if (!storage.CanSave)
                    {
                        model.ActionMessage = text.Get("Library_DownloadUnavailable");
                        return;
                    }
                    chosen = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = text.Get("Library_SaveTitle"),
                        SuggestedFileName = fileName,
                        // Android's picker appends DefaultExtension even if the suggested name includes it.
                        DefaultExtension = OperatingSystem.IsAndroid() ? null : extension.TrimStart('.'),
                        SuggestedStartLocation = suggestedFolder,
                        ShowOverwritePrompt = true,
                        FileTypeChoices = string.IsNullOrEmpty(extension) ? null :
                        [
                            new FilePickerFileType(extension[1..].ToUpperInvariant()) { Patterns = [$"*{extension}"] }
                        ]
                    });
                    if (chosen is null) return;
                    // ACTION_CREATE_DOCUMENT always creates a new document, safe to remove on failure.
                    createdDocument = OperatingSystem.IsAndroid();
                    path = UsesDocumentDownloadFolder ? null : chosen.TryGetLocalPath();
                    if (path is null)
                    {
                        transferPath = Path.Combine(Path.GetTempPath(), $"booruchan-{Guid.NewGuid():N}{extension}");
                        path = transferPath;
                    }
                }
                else
                {
                    path = NextAvailablePath(localFolder!, fileName);
                }
            }

            cancellation.Token.ThrowIfCancellationRequested();
            model.DownloadProgress = 0;
            model.DownloadIndeterminate = true;
            model.IsDownloading = true;
            model.ActionMessage = text.Get("Library_Downloading");
            using var background = await StartBackgroundDownloadAsync(cancellation);
            if (model.IsPostBlocked(post))
            {
                model.ActionMessage = text.Get("TagBlocks_PostBlocked");
                return;
            }
            historyOutcome = DownloadHistoryOutcome.Failed;
            background?.Report(0, null);
            var progress = new Progress<double?>(fraction =>
            {
                if (!ReferenceEquals(_downloadCancellation, cancellation) || cancellation.IsCancellationRequested)
                    return;
                model.DownloadIndeterminate = !fraction.HasValue;
                model.DownloadProgress = fraction.GetValueOrDefault() * 100;
                background?.Report((int)model.DownloadProgress, fraction.HasValue ? 100 : null);
            });
            await new DownloadRetry().ExecuteAsync(async token =>
            {
                await SaveMediaFileAsync(downloader, media, path, progress, token, overwrite: needsPicker).ConfigureAwait(false);
                return true;
            }, cancellation.Token);
            if (mobileFolder is not null)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var availableName = await NextAvailableDocumentNameAsync(mobileFolder, fileName);
                chosen = await mobileFolder.CreateFileAsync(availableName)
                    ?? throw new IOException("The selected download folder refused to create the file.");
                createdDocument = true;
            }
            if (transferPath is not null && chosen is not null)
            {
                // Validate the full download before opening a mobile document-provider destination.
                await using var input = File.OpenRead(transferPath);
                await using var output = await chosen.OpenWriteAsync();
                await input.CopyToAsync(output, cancellation.Token);
                if (output.CanSeek)
                    output.SetLength(output.Position);
                await output.FlushAsync(cancellation.Token);
            }
            documentSaved = true;
            historyName = chosen?.Name ?? Path.GetFileName(path);
            historyOutcome = DownloadHistoryOutcome.Succeeded;
            _downloadFolder = transferPath is null ? Path.GetDirectoryName(path) : null;
            model.CanShowDownloadFolder = _downloadFolder is not null;
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Library_DownloadSaved"),
                chosen?.Name ?? Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (historyOutcome is not null) historyOutcome = DownloadHistoryOutcome.Canceled;
            model.ActionMessage = text.Get("Library_DownloadCanceled");
        }
        catch (OriginalMediaUnavailableException)
        {
            model.ActionMessage = text.Get("Library_OriginalUnavailable");
        }
        catch (UnauthorizedAccessException)
        {
            model.ActionMessage = text.Get("Library_FolderAccessFailed");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Unable to save selected media: {0}", ex.Message);
            model.ActionMessage = text.Get("Library_DownloadFailed");
        }
        finally
        {
            // Release the transfer lock even if a document provider fails during cleanup.
            _downloadCancellation = null;
            model.IsDownloading = false;
            if (createdDocument && !documentSaved && chosen is not null)
            {
                try { await chosen.DeleteAsync(); }
                catch (Exception error) { Trace.TraceWarning("Unable to remove an incomplete document: {0}", error.GetType().Name); }
            }
            DisposeDownloadItem(chosen);
            DisposeDownloadItem(mobileFolder);
            if (transferPath is not null)
            {
                try { File.Delete(transferPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (historyOutcome is { } outcome)
                await RecordDownloadHistoryAsync(new DownloadHistoryEntry(DateTimeOffset.UtcNow,
                    model.Sites.FirstOrDefault(site => site.Id == post.SiteId)?.Name ?? post.PostUrl.Host,
                    historyName, false, outcome, documentSaved ? 1 : 0, 0,
                    outcome == DownloadHistoryOutcome.Failed ? 1 : 0));
        }
    }

    private static void DisposeDownloadItem(IStorageItem? item)
    {
        try { item?.Dispose(); }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to release a download document: {0}", error.GetType().Name);
        }
    }

    private static bool UsesDocumentDownloadFolder => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    private async Task RestoreDownloadFolderAsync()
    {
        if (Gallery is not { } model || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage ||
            App.Services?.GetService<DownloadFolderStore>() is not { } store) return;
        using var folder = await store.RestoreAsync(storage);
        if (folder is not null && ReferenceEquals(Gallery, model) && _downloadCancellation is null &&
            string.IsNullOrEmpty(model.DownloadFolderName))
            SetDownloadFolder(folder);
    }

    private async void OnChooseDownloadFolder(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { } model || _downloadCancellation is not null ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        BulkDownloadButton.Flyout?.Hide();
        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        try
        {
            using var folder = await GetDownloadFolderAsync(storage, forcePicker: true);
            if (folder is not null)
                model.ActionMessage = string.Format(LocalizationService.Instance.CurrentLanguage,
                    LocalizationService.Instance.Get("Library_FolderSelected"), folder.Name);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to select the download folder: {0}", error.GetType().Name);
            model.ActionMessage = LocalizationService.Instance.Get("Library_FolderAccessFailed");
        }
        finally { _downloadCancellation = null; }
    }

    private async Task<IStorageFolder?> GetDownloadFolderAsync(IStorageProvider storage, bool forcePicker)
    {
        var store = App.Services?.GetService<DownloadFolderStore>();
        var previous = store is null ? null : await store.RestoreAsync(storage);
        if (!forcePicker && previous is not null)
        {
            SetDownloadFolder(previous);
            return previous;
        }

        using (previous)
        {
            var text = LocalizationService.Instance;
            if (!storage.CanPickFolder)
            {
                if (Gallery is { } unavailable) unavailable.ActionMessage = text.Get("Bulk_PickUnavailable");
                return null;
            }
            if (Gallery is { } model)
                model.ActionMessage = text.Get(UsesDocumentDownloadFolder ? "Library_ChooseFolderHint" : "Bulk_ChooseFolder");
            using var downloads = UsesDocumentDownloadFolder || previous is not null
                ? null : await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads);
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = text.Get("Library_ChooseFolder"), SuggestedStartLocation = previous ?? downloads, AllowMultiple = false
            });
            if (folders.Count == 0)
            {
                if (Gallery is { } canceled) canceled.ActionMessage = null;
                return null;
            }
            var selected = folders[0];
            try
            {
                if (store is not null) await store.RememberAsync(selected);
                SetDownloadFolder(selected);
                return selected;
            }
            catch
            {
                selected.Dispose();
                throw;
            }
        }
    }

    private void SetDownloadFolder(IStorageFolder folder)
    {
        _downloadFolder = UsesDocumentDownloadFolder ? null : folder.TryGetLocalPath();
        if (Gallery is not { } model) return;
        model.DownloadFolderName = folder.Name;
        model.CanShowDownloadFolder = _downloadFolder is not null;
    }

    private static async Task<string> NextAvailableDocumentNameAsync(IStorageFolder folder, string fileName)
    {
        var candidate = fileName;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var suffix = 2; ; suffix++)
        {
            var existing = await folder.GetFileAsync(candidate);
            if (existing is null) return candidate;
            DisposeDownloadItem(existing);
            candidate = $"{stem} ({suffix}){extension}";
        }
    }

    private static async Task<IBackgroundDownloadSession?> StartBackgroundDownloadAsync(CancellationTokenSource cancellation)
    {
        if (App.BackgroundDownloads is not { } service) return null;
        try
        {
            return await service.StartAsync(cancellation.Cancel, cancellation.Token);
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested)
        {
            // The Android service can be refused during the transition back from a system picker.
            Trace.TraceWarning("Download will continue in the app: {0}", error.GetType().Name);
            return null;
        }
    }

    private static async Task SaveMediaFileAsync(MediaDownloader downloader, NozomiMedia media, string path,
        IProgress<double?>? progress, CancellationToken token, bool overwrite)
    {
        if (media.HasOriginal != true)
            throw new OriginalMediaUnavailableException();
        using var cached = media.IsVideo ? null : App.Services?.GetService<ImageLoader>()?.TryOpenCachedPreview(media.MediaUrl);
        if (cached is not null)
            await downloader.SaveCachedAsync(cached, path, progress, token, overwrite).ConfigureAwait(false);
        else
            await downloader.DownloadAsync(media.MediaUrl, path, progress, token, overwrite).ConfigureAwait(false);
    }

    private static async Task<NozomiMedia> ResolveOriginalMediaAsync(NozomiPost post, NozomiMedia media,
        IReadOnlyList<BooruSite> sites, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (media.HasOriginal == true) return media;
        if (media.HasOriginal == false) throw new OriginalMediaUnavailableException();
        var site = sites.FirstOrDefault(source => source.Id == post.SiteId);
        if (site is null) throw new OriginalMediaUnavailableException();
        var refreshed = site.Engine == BooruEngine.Nozomi
            ? await (App.Services?.GetService<NozomiClient>()?.GetPostAsync(post.Id, token)
                ?? Task.FromResult<NozomiPost?>(null)).ConfigureAwait(false)
            : await (App.Services?.GetService<RemoteBooruClient>()?.GetPostAsync(site, post.Id, token)
                ?? Task.FromResult<NozomiPost?>(null)).ConfigureAwait(false);
        // Match the saved item even if the source reordered a multi-image post.
        var original = refreshed?.MediaItems.FirstOrDefault(item =>
            item.MediaUrl == media.MediaUrl || item.ThumbnailUrl == media.ThumbnailUrl);
        if (original is null && post.MediaItems.Count == 1 && refreshed?.MediaItems.Count == 1)
            original = refreshed.MediaItems[0];
        if (original is not { HasOriginal: true })
            throw new OriginalMediaUnavailableException();
        return original;
    }

    private sealed class OriginalMediaUnavailableException : IOException
    {
        public OriginalMediaUnavailableException() : base("The source did not provide the original media.") { }
    }

    private static string NextAvailablePath(string folder, string fileName)
    {
        var target = Path.Combine(folder, fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (int suffix = 2; File.Exists(target) || Directory.Exists(target); suffix++)
            target = Path.Combine(folder, $"{baseName} ({suffix}){extension}");
        return target;
    }

    private static string DownloadFileName(NozomiPost post, NozomiMedia media, int? mediaNumber)
    {
        var host = Uri.TryCreate(post.SiteId, UriKind.Absolute, out var site) && site.Scheme is "http" or "https"
            ? site.IdnHost : "booru";
        var prefix = host.Equals("nozomi.la", StringComparison.OrdinalIgnoreCase) ? "nozomi" :
            string.Concat(host.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-'
                ? character : '-')).Trim('.', '-');
        if (prefix.Length == 0) prefix = "booru";
        // Leave space for the post ID and media number within Windows filename limits.
        if (prefix.Length > 100) prefix = prefix[..100];

        var extension = Path.GetExtension(media.MediaUrl.AbsolutePath).ToLowerInvariant();
        if (!IsMediaExtension(extension, media.IsVideo))
            extension = "." + media.Extension.TrimStart('.').ToLowerInvariant();
        if (!IsMediaExtension(extension, media.IsVideo))
            extension = ".bin";

        var suffix = mediaNumber.HasValue ? $"-{mediaNumber.Value}" : "";
        return $"{prefix}-{post.Id}{suffix}{extension}";
    }

    private static bool IsMediaExtension(string extension, bool isVideo) => isVideo
        ? extension is ".mp4" or ".webm" or ".m4v" or ".mov" or ".mkv" or ".avi" or ".ogv"
        : extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".bmp" or ".tif" or ".tiff" or ".jxl";

    private async void OnShowDownloadFolder(object? sender, RoutedEventArgs e)
    {
        if (_downloadFolder is not { } folder || Gallery is not { } model || TopLevel.GetTopLevel(this) is not { } owner)
            return;

        try
        {
            if (Directory.Exists(folder) && await owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
                return;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Unable to open download folder: {0}", ex.Message);
        }
        model.ActionMessage = LocalizationService.Instance.Get("Library_FolderUnavailable");
    }
}
