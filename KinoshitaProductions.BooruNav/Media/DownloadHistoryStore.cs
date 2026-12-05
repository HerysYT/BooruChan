using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

public enum DownloadHistoryOutcome { Succeeded, Failed, Canceled }

public sealed record DownloadHistoryEntry(DateTimeOffset CompletedAt, string Source, string? FileName,
    bool IsBulk, DownloadHistoryOutcome Outcome, int Saved, int Skipped, int Failed);

/// <summary>Stores a bounded transfer history without source URLs or authentication data.</summary>
public sealed class DownloadHistoryStore(string path)
{
    public const int MaximumEntries = 100;

    public async Task<IReadOnlyList<DownloadHistoryEntry>> ReadAsync()
    {
        using var lease = await LockAsync().ConfigureAwait(false);
        return await ReadDocumentAsync().ConfigureAwait(false);
    }

    public async Task AppendAsync(DownloadHistoryEntry entry)
    {
        using var lease = await LockAsync().ConfigureAwait(false);
        var entries = await ReadDocumentAsync().ConfigureAwait(false);
        await WriteAsync(entries.Prepend(entry with
        {
            Source = Limit(entry.Source, 128),
            FileName = entry.FileName is null ? null : Limit(Path.GetFileName(entry.FileName), 260)
        }).Take(MaximumEntries).ToArray()).ConfigureAwait(false);
    }

    public async Task ClearAsync()
    {
        using var lease = await LockAsync().ConfigureAwait(false);
        await WriteAsync([]).ConfigureAwait(false);
    }

    private async Task<DownloadHistoryEntry[]> ReadDocumentAsync()
    {
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous); }
        catch (FileNotFoundException) { return []; }
        await using (stream)
        {
            if (stream.Length > 1024 * 1024) throw new InvalidDataException("Download history is too large.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream).ConfigureAwait(false);
            if (document is not { Version: 1, Entries: not null } || document.Entries.Length > MaximumEntries ||
                document.Entries.Any(entry => entry is null || entry.Source is null || entry.Source.Length > 128 ||
                    entry.FileName?.Length > 260 || !Enum.IsDefined(entry.Outcome) ||
                    entry.Saved < 0 || entry.Skipped < 0 || entry.Failed < 0))
                throw new InvalidDataException("Unsupported download history.");
            return document.Entries;
        }
    }

    private async Task WriteAsync(DownloadHistoryEntry[] entries)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, new Document(1, entries)).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<FileStream> LockAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw;
                await Task.Delay(40).ConfigureAwait(false);
            }
        }
    }

    private static string Limit(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];
    private sealed record Document(int Version, DownloadHistoryEntry[] Entries);
}
