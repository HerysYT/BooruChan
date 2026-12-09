using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

/// <summary>Streams one job at a time; jobs may use their own bounded file concurrency.</summary>
public sealed class DownloadJobQueue
{
    private sealed record Job(Func<CancellationTokenSource, Task> Run, TaskCompletionSource Completion, string? Key);
    private readonly Queue<Job> _pending = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private CancellationTokenSource? _active;
    private bool _running;

    // Enqueue and Cancel are called on the owning UI context, preserved by RunAsync.
    public int Count => _pending.Count + (_active is null ? 0 : 1);
    public event Action<int>? CountChanged;

    public Task EnqueueAsync(Func<CancellationTokenSource, Task> run, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (key is not null && !_keys.Add(key)) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.Enqueue(new Job(run, completion, key));
        CountChanged?.Invoke(Count);
        if (!_running) _ = RunAsync();
        return completion.Task;
    }

    public void Cancel()
    {
        while (_pending.TryDequeue(out var job))
        {
            if (job.Key is not null) _keys.Remove(job.Key);
            job.Completion.TrySetCanceled();
        }
        _active?.Cancel();
        CountChanged?.Invoke(Count);
    }

    private async Task RunAsync()
    {
        _running = true;
        try
        {
            while (_pending.TryDequeue(out var job))
            {
                using var cancellation = new CancellationTokenSource();
                _active = cancellation;
                CountChanged?.Invoke(Count);
                try
                {
                    await job.Run(cancellation);
                    job.Completion.TrySetResult();
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    job.Completion.TrySetCanceled(cancellation.Token);
                }
                catch (Exception error) { job.Completion.TrySetException(error); }
                finally
                {
                    _active = null;
                    if (job.Key is not null) _keys.Remove(job.Key);
                    CountChanged?.Invoke(Count);
                }
            }
        }
        finally { _running = false; }
    }
}
