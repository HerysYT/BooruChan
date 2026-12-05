using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.Gallery;

public sealed record FavoriteChange(bool IsFavorite, IReadOnlyList<NozomiPost> Posts);
public sealed record FavoriteImport(int AddedCount, IReadOnlyList<NozomiPost> Posts);

public sealed class FavoriteStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IgnoreReadOnlyProperties = true };
    private readonly string _path;

    public FavoriteStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public async Task<IReadOnlyList<NozomiPost>> ListAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        return await ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    public bool IsStoragePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.Equals(_path, comparison) || fullPath.Equals(_path + ".lock", comparison);
    }

    public async Task<FavoriteChange> ToggleAsync(NozomiPost post, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ValidatePost(post);
        using var lease = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        var posts = await ReadAsync(cancellationToken).ConfigureAwait(false);
        int position = posts.FindIndex(item => (item.SiteId, item.Id) == (post.SiteId, post.Id));
        bool isFavorite = position < 0;
        if (isFavorite)
            posts.Insert(0, post);
        else
            posts.RemoveAt(position);
        await WriteAsync(posts, cancellationToken).ConfigureAwait(false);
        return new FavoriteChange(isFavorite, posts);
    }

    public async Task<int> ExportAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var posts = await ListAsync(cancellationToken).ConfigureAwait(false);
        await JsonSerializer.SerializeAsync(destination, posts, JsonOptions, cancellationToken).ConfigureAwait(false);
        return posts.Count;
    }

    public async Task<FavoriteImport> ImportAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Validate the entire import before acquiring the write lock or changing existing data.
        var imported = await ReadPostsAsync(source, allowDuplicates: true, cancellationToken).ConfigureAwait(false);
        using var lease = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        var posts = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var identities = posts.Select(post => (post.SiteId, post.Id)).ToHashSet();
        var added = imported.Where(post => identities.Add((post.SiteId, post.Id))).ToList();
        if (added.Count > 0)
        {
            posts.InsertRange(0, added);
            await WriteAsync(posts, cancellationToken).ConfigureAwait(false);
        }
        return new FavoriteImport(added.Count, posts);
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Keep this file after releasing the handle so other instances always lock the same inode.
                return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                    throw new IOException("Os favoritos estão sendo usados por outra instância. Tente novamente.", error);
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }

    private async Task<List<NozomiPost>> ReadAsync(CancellationToken token)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        await using (stream)
            return await ReadPostsAsync(stream, allowDuplicates: false, token).ConfigureAwait(false);
    }

    private static async Task<List<NozomiPost>> ReadPostsAsync(Stream stream, bool allowDuplicates, CancellationToken token)
    {
        List<NozomiPost> posts;
        try
        {
            posts = await JsonSerializer.DeserializeAsync<List<NozomiPost>>(stream, JsonOptions, token)
                .ConfigureAwait(false) ?? throw new InvalidDataException("O arquivo de favoritos está vazio ou inválido.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Não foi possível ler os favoritos. O arquivo original foi preservado.", error);
        }
        var ids = new HashSet<(string SiteId, uint Id)>();
        foreach (var post in posts)
        {
            ValidatePost(post);
            if (!ids.Add((post.SiteId, post.Id)) && !allowDuplicates)
                throw new InvalidDataException("O arquivo de favoritos contém identificadores duplicados.");
        }
        return posts;
    }

    private async Task WriteAsync(IReadOnlyList<NozomiPost> posts, CancellationToken token)
    {
        string temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, posts, JsonOptions, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(_path))
                File.Replace(temporaryPath, _path, null);
            else
                File.Move(temporaryPath, _path);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // A leftover temporary file must not turn a successful commit into a reported failure.
            }
            catch (UnauthorizedAccessException)
            {
                // The committed favorites remain valid even if antivirus prevents temporary-file cleanup.
            }
        }
    }

    private static void ValidatePost(NozomiPost post)
    {
        if (post is null || post.MediaItems is not { Count: > 0 } || post.Tags is null ||
            post.Tags.Any(tag => tag is null))
            throw new InvalidDataException("Os favoritos contêm um post incompleto.");
        if (!Uri.TryCreate(post.SiteId, UriKind.Absolute, out var site) || !IsWebUri(site) ||
            (post.SourcePage is not null && !IsWebUri(post.SourcePage)))
            throw new InvalidDataException("Os favoritos contêm um endereço de origem inválido.");
        foreach (var media in post.MediaItems)
        {
            if (media is null || !IsWebUri(media.ThumbnailUrl) || !IsWebUri(media.PreviewUrl) ||
                !IsWebUri(media.MediaUrl) || string.IsNullOrWhiteSpace(media.Extension) ||
                media.Width < 0 || media.Height < 0)
                throw new InvalidDataException("Os favoritos contêm dados de mídia inválidos.");
        }
    }

    private static bool IsWebUri(Uri uri) => uri is { IsAbsoluteUri: true } && uri.Scheme is "http" or "https";
}
