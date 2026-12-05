using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Boorus;

public sealed class SearchLibraryState
{
    public const int MaximumQueryLength = 4096;
    public const int MaximumSavedPerSite = 100;
    public const int MaximumRecentPerSite = 50;
    public const int MaximumSites = 100;
    public static SearchLibraryState Empty { get; } = new(false, new(), new());
    private readonly Dictionary<string, string[]> _saved;
    private readonly Dictionary<string, string[]> _recent;

    internal SearchLibraryState(bool enabled, Dictionary<string, string[]> saved, Dictionary<string, string[]> recent)
    {
        HistoryEnabled = enabled;
        _saved = Validate(saved, MaximumSavedPerSite);
        _recent = Validate(recent, MaximumRecentPerSite);
    }

    public bool HistoryEnabled { get; }
    public bool HasHistory => _recent.Values.Any(queries => queries.Length > 0);
    public IReadOnlyList<string> GetSaved(string siteId) => Array.AsReadOnly(_saved.GetValueOrDefault(siteId) ?? []);
    public IReadOnlyList<string> GetRecent(string siteId) => Array.AsReadOnly(_recent.GetValueOrDefault(siteId) ?? []);
    internal Dictionary<string, string[]> ExportSaved() => new(_saved, StringComparer.Ordinal);
    internal Dictionary<string, string[]> ExportRecent() => new(_recent, StringComparer.Ordinal);

    internal SearchLibraryState ToggleSaved(string siteId, string query)
    {
        ValidateSite(siteId);
        query = NormalizeQuery(query);
        if (query.Length == 0) throw new ArgumentException("Enter a query to save.", nameof(query));
        var saved = ExportSaved();
        var existing = _saved.GetValueOrDefault(siteId) ?? [];
        var present = existing.Contains(query, StringComparer.Ordinal);
        if (!present && existing.Length >= MaximumSavedPerSite)
            throw new ArgumentException("The saved search list is full.", nameof(query));
        var values = present ? existing.Where(value => value != query).ToArray() : new[] { query }.Concat(existing).ToArray();
        if (values.Length == 0) saved.Remove(siteId);
        else saved[siteId] = values;
        return new(HistoryEnabled, saved, ExportRecent());
    }

    internal SearchLibraryState SetHistoryEnabled(bool enabled) => new(enabled, ExportSaved(), ExportRecent());
    internal SearchLibraryState ClearHistory() => new(HistoryEnabled, ExportSaved(), new());

    internal SearchLibraryState Record(string siteId, string query)
    {
        ValidateSite(siteId);
        query = NormalizeQuery(query);
        if (!HistoryEnabled || query.Length == 0) return this;
        var recent = ExportRecent();
        recent[siteId] = new[] { query }.Concat(_recent.GetValueOrDefault(siteId) ?? [])
            .Distinct(StringComparer.Ordinal).Take(MaximumRecentPerSite).ToArray();
        return new(HistoryEnabled, ExportSaved(), recent);
    }

    private static Dictionary<string, string[]> Validate(Dictionary<string, string[]> source, int maximum)
    {
        if (source.Count > MaximumSites) throw new ArgumentException("Too many sites in the search library.");
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (site, queries) in source)
        {
            ValidateSite(site);
            if (queries is null || queries.Length > maximum || queries.Any(query => query is null))
                throw new ArgumentException("Invalid search list.");
            result.Add(site, queries.Select(NormalizeQuery).Where(query => query.Length > 0)
                .Distinct(StringComparer.Ordinal).ToArray());
        }
        return result;
    }

    private static void ValidateSite(string site)
    {
        if (string.IsNullOrWhiteSpace(site) || site.Length > 512)
            throw new ArgumentException("Invalid site identifier.", nameof(site));
    }

    private static string NormalizeQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        query = query.Trim();
        if (query.Length > MaximumQueryLength || query.Any(character => char.IsControl(character) && !char.IsWhiteSpace(character)))
            throw new ArgumentException("Invalid search query.", nameof(query));
        return query;
    }
}

public sealed class SearchLibraryStore
{
    private const int MaximumFileSize = 4 * 1024 * 1024;
    private readonly string _path;
    public SearchLibraryStore(string path) => _path = Path.GetFullPath(path);

    public async Task<SearchLibraryState> LoadAsync(CancellationToken token = default)
    {
        using var lease = await AcquireLockAsync(token).ConfigureAwait(false);
        return await ReadAsync(token).ConfigureAwait(false);
    }

    internal async Task<SearchLibraryState> UpdateAsync(Func<SearchLibraryState, SearchLibraryState> update,
        CancellationToken token = default)
    {
        using var lease = await AcquireLockAsync(token).ConfigureAwait(false);
        var previous = await ReadAsync(token).ConfigureAwait(false);
        var next = update(previous);
        if (ReferenceEquals(previous, next)) return next;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next.HistoryEnabled, next.ExportSaved(), next.ExportRecent()));
        if (payload.Length > MaximumFileSize) throw new ArgumentException("Search library is too large.");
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

    private async Task<SearchLibraryState> ReadAsync(CancellationToken token)
    {
        FileStream stream;
        try { stream = new(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous); }
        catch (FileNotFoundException) { return SearchLibraryState.Empty; }
        await using (stream)
        {
            if (stream.Length > MaximumFileSize) throw new InvalidDataException("Search library is too large.");
            try
            {
                var document = await JsonSerializer.DeserializeAsync<Document>(stream, cancellationToken: token).ConfigureAwait(false);
                if (document is not { Version: 1, Saved: not null, Recent: not null })
                    throw new InvalidDataException("Unsupported search library. Original file preserved.");
                return new(document.HistoryEnabled, document.Saved, document.Recent);
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new InvalidDataException("Invalid search library. Original file preserved.", error);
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
            try { return new(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                    throw new IOException("The search library is in use by another instance.", error);
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }

    private sealed record Document(int Version, bool HistoryEnabled, Dictionary<string, string[]> Saved,
        Dictionary<string, string[]> Recent);
}
