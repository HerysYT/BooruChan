using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.Media;

public static class DownloadFileNames
{
    public static string Canonical(NozomiPost post, NozomiMedia media, int? mediaNumber)
    {
        var name = Legacy(post, media, mediaNumber);
        if (BooruSite.IsDefault(post.SiteId))
            return name;
        var source = SHA256.HashData(Encoding.UTF8.GetBytes(post.SiteId));
        return Convert.ToHexString(source.AsSpan(0, 6)).ToLowerInvariant() + "-" + name;
    }

    public static string Legacy(NozomiPost post, NozomiMedia media, int? mediaNumber)
    {
        var host = Uri.TryCreate(post.SiteId, UriKind.Absolute, out var site) && site.Scheme is "http" or "https"
            ? site.IdnHost : "booru";
        var prefix = host.Equals("nozomi.la", StringComparison.OrdinalIgnoreCase) ? "nozomi" :
            string.Concat(host.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-'
                ? character : '-')).Trim('.', '-');
        if (prefix.Length == 0) prefix = "booru";
        if (prefix.Length > 100) prefix = prefix[..100];

        var extension = Path.GetExtension(media.MediaUrl.AbsolutePath).ToLowerInvariant();
        if (!IsMediaExtension(extension, media.IsVideo))
            extension = "." + media.Extension.TrimStart('.').ToLowerInvariant();
        if (!IsMediaExtension(extension, media.IsVideo))
            extension = ".bin";

        var id = post.Id.ToString(CultureInfo.InvariantCulture);
        var suffix = mediaNumber.HasValue ? "-" + mediaNumber.Value.ToString(CultureInfo.InvariantCulture) : "";
        return prefix + "-" + id + suffix + extension;
    }

    internal static IEnumerable<string> Candidates(NozomiPost post, NozomiMedia media, int? mediaNumber)
    {
        var canonical = Canonical(post, media, mediaNumber);
        yield return canonical;
        // Old single-file saves used the host alone. A custom subpath or port can share that host and post ID.
        if (!BooruSite.IsDefault(post.SiteId) && Uri.TryCreate(post.SiteId, UriKind.Absolute, out var site) &&
            site.IsDefaultPort && site.AbsolutePath == "/")
            yield return Legacy(post, media, mediaNumber);
    }

    public static async Task<string?> FindExistingAsync(IStorageFolder folder, string? localPath,
        NozomiPost post, NozomiMedia media, int? mediaNumber, CancellationToken token,
        DownloadFolderFiles? snapshot = null)
    {
        foreach (var canonical in Candidates(post, media, mediaNumber))
        {
            token.ThrowIfCancellationRequested();
            if (await ExistsAsync(folder, localPath, canonical).ConfigureAwait(false)) return canonical;
            if (snapshot?.Find(canonical) is { } previous &&
                !StringComparer.Ordinal.Equals(previous, canonical) &&
                await ExistsAsync(folder, localPath, previous).ConfigureAwait(false)) return previous;
        }
        return null;
    }

    private static async Task<bool> ExistsAsync(IStorageFolder folder, string? localPath, string name)
    {
        if (localPath is not null) return File.Exists(Path.Combine(localPath, name));
        var file = await folder.GetFileAsync(name).ConfigureAwait(false);
        Release(file);
        return file is not null;
    }

    internal static void Release(IStorageItem? item)
    {
        try { item?.Dispose(); }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to close a download folder item: {0}", error.GetType().Name);
        }
    }

    private static bool IsMediaExtension(string extension, bool isVideo) => isVideo
        ? extension is ".mp4" or ".webm" or ".m4v" or ".mov" or ".mkv" or ".avi" or ".ogv"
        : extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".bmp" or ".tif" or ".tiff" or ".jxl";
}

public sealed class DownloadFolderFiles
{
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public bool Add(string fileName)
    {
        if (Path.GetFileName(fileName) != fileName || fileName.IndexOfAny(['/', '\\']) >= 0)
            return false;

        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var suffix = stem.LastIndexOf(" (", StringComparison.Ordinal);
        if (suffix >= 0 && stem.EndsWith(')') && int.TryParse(stem.AsSpan(suffix + 2, stem.Length - suffix - 3),
            NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1)
            return _names.TryAdd(stem[..suffix] + extension, fileName);
        // A plain filename takes precedence over an older suffixed copy.
        bool added = !_names.ContainsKey(fileName);
        _names[fileName] = fileName;
        return added;
    }

    internal string? Find(string name) => _names.GetValueOrDefault(name);

    public bool Contains(NozomiPost post, NozomiMedia media, int? mediaNumber) =>
        DownloadFileNames.Candidates(post, media, mediaNumber).Any(_names.ContainsKey);

    internal static Task<DownloadFolderFiles> ReadLocalAsync(string localPath, CancellationToken token) =>
        Task.Run(() =>
        {
            var files = new DownloadFolderFiles();
            foreach (var path in Directory.EnumerateFiles(localPath))
            {
                token.ThrowIfCancellationRequested();
                files.Add(Path.GetFileName(path));
            }
            return files;
        }, token);

    public static async Task<DownloadFolderFiles> ReadAsync(IStorageFolder folder, string? localPath,
        CancellationToken token)
    {
        if (localPath is not null) return await ReadLocalAsync(localPath, token).ConfigureAwait(false);
        var files = new DownloadFolderFiles();
        await foreach (var item in folder.GetItemsAsync().WithCancellation(token).ConfigureAwait(false))
        {
            try { if (item is IStorageFile) files.Add(item.Name); }
            finally { DownloadFileNames.Release(item); }
        }
        return files;
    }
}
