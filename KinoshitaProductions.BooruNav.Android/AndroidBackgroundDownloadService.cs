using System;
using Trace = System.Diagnostics.Trace;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.OS;
using KinoshitaProductions.BooruNav.Media;

namespace KinoshitaProductions.BooruNav.Android;

internal sealed class AndroidBackgroundDownloadService : IBackgroundDownloadService
{
    internal static readonly Handler MainHandler = new(Looper.MainLooper!);
    // Accessed only on Android's main thread, independently of any Activity or Avalonia view.
    internal static Session? Active { get; private set; }
    internal static DownloadForegroundService? Running { get; set; }

    internal static void OnMain(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper) action();
        else MainHandler.Post(action);
    }

    public async Task<IBackgroundDownloadSession> StartAsync(Action cancel, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        token.ThrowIfCancellationRequested();
        var ready = new TaskCompletionSource<IBackgroundDownloadSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        Session? session = null;
        OnMain(() =>
        {
            if (token.IsCancellationRequested)
            {
                ready.TrySetCanceled(token);
                return;
            }
            if (Active is not null)
            {
                ready.TrySetException(new InvalidOperationException("Another background download is still running."));
                return;
            }
            session = new Session(cancel, ready);
            Active = session;
            try
            {
                session.ObserveCancellation(token);
                if (token.IsCancellationRequested) return;
                var context = global::Android.App.Application.Context;
                var intent = new Intent(context, typeof(DownloadForegroundService));
                intent.PutExtra(DownloadForegroundService.SessionExtra, session.Id);
                context.StartForegroundService(intent);
            }
            catch (Exception error)
            {
                ready.TrySetException(error);
                session.Dispose();
            }
        });

        try
        {
            // Startup is asynchronous; never begin a transfer without successful foreground promotion.
            return await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        }
        catch
        {
            OnMain(() => session?.Dispose());
            throw;
        }
    }

    internal sealed class Session(Action cancel, TaskCompletionSource<IBackgroundDownloadSession> ready)
        : IBackgroundDownloadSession
    {
        private CancellationTokenRegistration _cancellation;
        private int _disposed;
        private int _cancelRequested;
        private long _lastNotification;
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        internal int Completed { get; private set; }
        internal int? Total { get; private set; }

        internal void ObserveCancellation(CancellationToken token) =>
            _cancellation = token.Register(() => ready.TrySetCanceled(token));

        internal void Started() => ready.TrySetResult(this);
        internal void Failed(Exception error) => ready.TrySetException(error);

        internal void Cancel()
        {
            if (IsDisposed || Interlocked.Exchange(ref _cancelRequested, 1) != 0) return;
            try { cancel(); }
            catch (Exception error) { Trace.TraceWarning("Download cancellation failed: {0}", error.GetType().Name); }
            // The caller owns stream disposal and partial-file cleanup; retain the session until then.
        }

        public void Report(int completed, int? total)
        {
            if (IsDisposed) return;
            OnMain(() =>
            {
                if (IsDisposed || !ReferenceEquals(Active, this)) return;
                Completed = Math.Max(0, completed);
                Total = total is > 0 ? Math.Max(total.Value, Completed) : null;
                var now = SystemClock.ElapsedRealtime();
                if (_lastNotification != 0 && now - _lastNotification < 1000 && Completed != Total) return;
                _lastNotification = now;
                Running?.UpdateNotification(this);
            });
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cancellation.Unregister();
            OnMain(() =>
            {
                ready.TrySetCanceled();
                if (!ReferenceEquals(Active, this)) return;
                Active = null;
                Running?.StopDownload();
            });
        }
    }
}
