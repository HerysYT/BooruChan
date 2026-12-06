using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

public sealed record VideoPreferences(bool StartMuted = true, int Volume = 100);

public sealed class VideoPreferencesStore(string path)
{
    private readonly SemaphoreSlim _writeGate = new(1);

    public async Task<VideoPreferences> LoadAsync()
    {
        try
        {
            var content = (await File.ReadAllTextAsync(path).ConfigureAwait(false)).Trim();
            if (bool.TryParse(content, out var legacyMuted))
                return new VideoPreferences(legacyMuted);
            using var json = JsonDocument.Parse(content);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new VideoPreferences();
            var muted = !root.TryGetProperty("startMuted", out var muteValue) ||
                muteValue.ValueKind != JsonValueKind.False;
            var volume = root.TryGetProperty("volume", out var volumeValue) &&
                volumeValue.ValueKind == JsonValueKind.Number && volumeValue.TryGetInt32(out var level)
                    ? Math.Clamp(level, 0, 100) : 100;
            return new VideoPreferences(muted, volume);
        }
        catch (FileNotFoundException) { return new VideoPreferences(); }
        catch (DirectoryNotFoundException) { return new VideoPreferences(); }
        catch (JsonException) { return new VideoPreferences(); }
    }

    public async Task SaveAsync(VideoPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        await _writeGate.WaitAsync().ConfigureAwait(false);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteBoolean("startMuted", preferences.StartMuted);
                json.WriteNumber("volume", Math.Clamp(preferences.Volume, 0, 100));
                json.WriteEndObject();
            }
            await File.WriteAllTextAsync(temporary, Encoding.UTF8.GetString(buffer.ToArray())).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            _writeGate.Release();
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
