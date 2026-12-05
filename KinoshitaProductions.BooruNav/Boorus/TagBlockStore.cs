using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Boorus;

public sealed class TagBlockStore
{
    private readonly string _path;
    public TagBlockStore(string path) => _path = Path.GetFullPath(path);

    public async Task<TagBlockState> LoadAsync(CancellationToken token = default)
    {
        using var lease = await AcquireLockAsync(token).ConfigureAwait(false);
        return await ReadAsync(token).ConfigureAwait(false);
    }

    public Task<TagBlockState> SaveAsync(string global, string siteId, string siteTags, CancellationToken token = default)
    {
        var requested = TagBlockState.Empty.With(global, siteId, siteTags);
        return SaveRulesAsync(requested.GetRules(), siteId, requested.GetRules(siteId), token);
    }

    public Task<TagBlockState> SaveRulesAsync(IReadOnlyList<TagRule> global, string siteId,
        IReadOnlyList<TagRule> siteRules, CancellationToken token = default)
    {
        // Validate before touching disk; merge under a cross-process lock so unrelated site rules survive.
        var requested = TagBlockState.Empty.With(global, siteId, siteRules);
        return UpdateAsync(current => current.With(requested.GetRules(), siteId, requested.GetRules(siteId)), token);
    }

    internal async Task<TagBlockState> UpdateAsync(Func<TagBlockState, TagBlockState> update, CancellationToken token = default)
    {
        using var lease = await AcquireLockAsync(token).ConfigureAwait(false);
        var current = await ReadAsync(token).ConfigureAwait(false);
        var next = update(current);
        if (ReferenceEquals(current, next))
            return current;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new RulesDocument(2, next.GetRules().ToArray(), next.ExportRuleSites()));
        if (payload.Length > 4 * 1024 * 1024)
            throw new ArgumentException("The saved tag block document would exceed its size limit.");
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(payload, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return next;
    }

    private async Task<TagBlockState> ReadAsync(CancellationToken token)
    {
        FileStream stream;
        try { stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous); }
        catch (FileNotFoundException) { return TagBlockState.Empty; }
        await using (stream)
        {
            if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Tag block file is too large.");
            try
            {
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out var version) ||
                    version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number))
                    throw new InvalidDataException("Invalid tag block file. Original file preserved.");
                if (number == 1)
                {
                    var legacy = root.Deserialize<LegacyDocument>();
                    if (legacy is not { Global: not null, Sites: not null } ||
                        legacy.Global.Any(tag => tag is null) || legacy.Sites.Any(pair =>
                            string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null || pair.Value.Any(tag => tag is null)))
                        throw new InvalidDataException("Invalid legacy tag block file. Original file preserved.");
                    return new TagBlockState(legacy.Global, legacy.Sites);
                }
                if (number == 2)
                {
                    var current = root.Deserialize<RulesDocument>();
                    if (current is not { Global: not null, Sites: not null })
                        throw new InvalidDataException("Invalid tag rule file. Original file preserved.");
                    return new TagBlockState(current.Global, current.Sites);
                }
                throw new InvalidDataException("Unsupported tag block file. Original file preserved.");
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new InvalidDataException("Invalid tag block file. Original file preserved.", error);
            }
        }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(15)) throw new IOException("Tag blocks are in use by another instance.", error);
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }

    private sealed record LegacyDocument(int Version, string[] Global, Dictionary<string, string[]> Sites);
    private sealed record RulesDocument(int Version, TagRule[] Global, Dictionary<string, TagRule[]> Sites);
}
