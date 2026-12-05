using System;
using Avalonia.Controls;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace KinoshitaProductions.BooruNav.Desktop;

internal sealed class VideoSurface : NativeControlHost
{
    private MediaPlayer? _player;
    private IntPtr _handle;

    public void AttachPlayer(MediaPlayer? player)
    {
        if (_player != null)
            _player.Hwnd = IntPtr.Zero;
        _player = player;
        if (_player != null)
            _player.Hwnd = _handle;
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _handle = handle.Handle;
        if (_player != null)
            _player.Hwnd = _handle;
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _handle = IntPtr.Zero;
        if (_player != null)
            _player.Hwnd = IntPtr.Zero;
        base.DestroyNativeControlCore(control);
    }
}
