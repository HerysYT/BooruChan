using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;

namespace KinoshitaProductions.BooruNav.Desktop;

internal sealed class VideoSurface(Action<IntPtr> attach, Func<Task> release) : NativeControlHost
{
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        attach(handle.Handle);
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        var released = release();
        if (released.IsCompletedSuccessfully)
        {
            base.DestroyNativeControlCore(control);
            return;
        }

        // Avalonia has already detached the HWND to its offscreen parent.
        // Delay destruction while Stop joins the decoder threads on a worker.
        DestroyWhenReleasedAsync(control, released);
    }

    private async void DestroyWhenReleasedAsync(IPlatformHandle control, Task released)
    {
        try { await released; }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to release video surface: {0}", error.GetType().Name);
        }
        finally { base.DestroyNativeControlCore(control); }
    }

}
