using KinoshitaProductions.BooruNav.Media;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class DownloadJobQueueTests
{
    [Fact]
    public async Task Large_queue_accepts_new_items_while_a_transfer_is_running_and_deduplicates_taps()
    {
        var queue = new DownloadJobQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var visited = new List<int>();
        var first = queue.EnqueueAsync(async cancellation =>
        {
            visited.Add(0);
            await release.Task.WaitAsync(cancellation.Token);
        }, "file-0");
        await queue.EnqueueAsync(_ => throw new InvalidOperationException("Duplicate should never run."), "file-0");
        var later = Enumerable.Range(1, 500).Select(number => queue.EnqueueAsync(_ =>
        {
            visited.Add(number);
            return Task.CompletedTask;
        }, "file-" + number)).ToArray();

        queue.Count.ShouldBe(501);
        visited.ShouldBe([0]);
        release.SetResult();
        await Task.WhenAll(later.Append(first));

        queue.Count.ShouldBe(0);
        visited.ShouldBe(Enumerable.Range(0, 501));
    }

    [Fact]
    public async Task Cancellation_discards_pending_jobs_and_allows_a_fresh_queue()
    {
        var queue = new DownloadJobQueue();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.EnqueueAsync(async cancellation =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellation.Token);
        }, "active");
        var pendingRan = false;
        var pending = queue.EnqueueAsync(_ =>
        {
            pendingRan = true;
            return Task.CompletedTask;
        }, "later");
        await started.Task;
        queue.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => active);
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        pendingRan.ShouldBeFalse();
        await queue.EnqueueAsync(_ => Task.CompletedTask, "active");
        queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Failed_job_does_not_drop_following_downloads()
    {
        var queue = new DownloadJobQueue();
        var failed = queue.EnqueueAsync(_ => Task.FromException(new IOException("Unavailable source.")));
        var saved = false;
        var next = queue.EnqueueAsync(_ =>
        {
            saved = true;
            return Task.CompletedTask;
        });
        await Should.ThrowAsync<IOException>(() => failed);
        await next;
        saved.ShouldBeTrue();
        queue.Count.ShouldBe(0);
    }
}
