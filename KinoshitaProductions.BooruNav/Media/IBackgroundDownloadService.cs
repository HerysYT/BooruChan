using System;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

/// <summary>Platform lifetime for a user-started transfer. Dispose after its final file write.</summary>
public interface IBackgroundDownloadService
{
    /// <summary>
    /// Start while the app is visible, after any destination picker. The callback must cancel
    /// the transfer; platform shutdown and the notification's cancel action can invoke it.
    /// Only one session may run at a time. Platform startup failures are propagated.
    /// </summary>
    Task<IBackgroundDownloadSession> StartAsync(Action cancel, CancellationToken token);
}

public interface IBackgroundDownloadSession : IDisposable
{
    void Report(int completed, int? total);
}
