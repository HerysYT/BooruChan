using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage ||
            App.Services?.GetService<MediaDownloader>() is not { } downloader)
        {
            model.ActionMessage = text.Get("Library_DownloadUnavailable");
            return;
        }

        var fileName = DownloadFileName(post, media, model.HasMultipleMedia ? model.MediaNumber : null);
        var extension = Path.GetExtension(fileName);
        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        IStorageFile? chosen = null;
        string? transferPath = null;
        try
        {
            using var lastFolder = _downloadFolder is null ? null : await storage.TryGetFolderFromPathAsync(_downloadFolder);
            using var downloads = lastFolder is null ? await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads) : null;
            var suggestedFolder = lastFolder ?? downloads;
            var localFolder = suggestedFolder?.TryGetLocalPath();
            var needsPicker = chooseLocation || localFolder is null;
            string? path;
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
                    DefaultExtension = extension.TrimStart('.'),
                    SuggestedStartLocation = suggestedFolder,
                    ShowOverwritePrompt = true,
                    FileTypeChoices = string.IsNullOrEmpty(extension) ? null :
                    [
                        new FilePickerFileType(extension[1..].ToUpperInvariant()) { Patterns = [$"*{extension}"] }
                    ]
                });
                if (chosen is null)
                    return;
                path = chosen.TryGetLocalPath();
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

            using var background = await StartBackgroundDownloadAsync(cancellation);
            background?.Report(0, null);
            model.DownloadProgress = 0;
            model.DownloadIndeterminate = true;
            model.IsDownloading = true;
            model.ActionMessage = text.Get("Library_Downloading");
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
            _downloadFolder = transferPath is null ? Path.GetDirectoryName(path) : null;
            model.CanShowDownloadFolder = _downloadFolder is not null;
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Library_DownloadSaved"),
                chosen?.Name ?? Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            model.ActionMessage = text.Get("Library_DownloadCanceled");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Unable to save selected media: {0}", ex.Message);
            model.ActionMessage = text.Get("Library_DownloadFailed");
        }
        finally
        {
            chosen?.Dispose();
            if (transferPath is not null)
            {
                try { File.Delete(transferPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            _downloadCancellation = null;
            model.IsDownloading = false;
        }
    }

    private static async Task<IBackgroundDownloadSession?> StartBackgroundDownloadAsync(CancellationTokenSource cancellation) =>
        App.BackgroundDownloads is { } service ? await service.StartAsync(cancellation.Cancel, cancellation.Token) : null;

    private static async Task SaveMediaFileAsync(MediaDownloader downloader, NozomiMedia media, string path,
        IProgress<double?>? progress, CancellationToken token, bool overwrite)
    {
        using var cached = media.IsVideo ? null : App.Services?.GetService<ImageLoader>()?.TryOpenCachedPreview(media.MediaUrl);
        if (cached is not null)
            await downloader.SaveCachedAsync(cached, path, progress, token, overwrite).ConfigureAwait(false);
        else
            await downloader.DownloadAsync(media.MediaUrl, path, progress, token, overwrite).ConfigureAwait(false);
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
