using System;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Media;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    private readonly VideoPreferencesStore? _videoPreferences;
    private bool _startMutedChanged;
    private bool _videoVolumeChanged;
    private bool _restoringVideoPreferences;
    private Task? _videoPreferencesLoad;
    private Task? _videoPreferencesSave;
    private long _videoPreferencesRevision;
    private int _videoVolume = 100;

    [ObservableProperty] private bool _startVideosMuted = true;

    public int VideoVolume
    {
        get => _videoVolume;
        set
        {
            if (!SetProperty(ref _videoVolume, Math.Clamp(value, 0, 100)) || _restoringVideoPreferences)
                return;
            _videoVolumeChanged = true;
            QueueVideoPreferencesSave();
        }
    }

    public Task InitializeVideoPreferencesAsync() => _videoPreferencesLoad ??= RestoreVideoPreferencesAsync();

    public async Task FlushVideoPreferencesAsync()
    {
        await InitializeVideoPreferencesAsync();
        while (_videoPreferencesSave is { } pending)
            await pending;
    }

    private async Task RestoreVideoPreferencesAsync()
    {
        if (_videoPreferences is null) return;
        try
        {
            var preferences = await _videoPreferences.LoadAsync();
            _restoringVideoPreferences = true;
            if (!_startMutedChanged)
                StartVideosMuted = preferences.StartMuted;
            if (!_videoVolumeChanged)
                VideoVolume = preferences.Volume;
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to read video preferences: {0}", error.GetType().Name);
        }
        finally
        {
            _restoringVideoPreferences = false;
        }
    }

    partial void OnStartVideosMutedChanged(bool value)
    {
        if (_restoringVideoPreferences) return;
        _startMutedChanged = true;
        QueueVideoPreferencesSave();
    }

    private void QueueVideoPreferencesSave()
    {
        if (_videoPreferences is null) return;
        _videoPreferencesRevision++;
        _videoPreferencesSave ??= SaveVideoPreferencesAsync();
    }

    private async Task SaveVideoPreferencesAsync()
    {
        // Give the caller a task before starting the writer and combine changes
        // made together. A drag keeps only the latest snapshot after each write.
        await Task.Yield();
        try
        {
            await InitializeVideoPreferencesAsync();
            long savedRevision;
            do
            {
                savedRevision = _videoPreferencesRevision;
                try
                {
                    await _videoPreferences!.SaveAsync(new VideoPreferences(StartVideosMuted, VideoVolume));
                }
                catch (Exception error)
                {
                    Trace.TraceWarning("Unable to save video preferences: {0}", error.GetType().Name);
                    ActionMessage = _text.Get("Player_PreferenceWriteFailed");
                }
            }
            while (savedRevision != _videoPreferencesRevision);
        }
        finally
        {
            _videoPreferencesSave = null;
        }
    }
}
