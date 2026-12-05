using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

public sealed class DownloadHttpException(string message, HttpStatusCode statusCode,
    TimeSpan? retryAfter = null, Exception? innerException = null)
    : HttpRequestException(message, innerException, statusCode)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

// Only network payload failures use this marker; disk and cache errors must not be retried.
public sealed class IncompleteDownloadException(string message, Exception? innerException = null)
    : IOException(message, innerException);

public sealed class DownloadRetry(TimeProvider? timeProvider = null)
{
    private const int MaximumAttempts = 3;
    private static readonly TimeSpan MaximumServerDelay = TimeSpan.FromMinutes(2);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly object _sync = new();
    private DateTimeOffset _resumeAt;
    private Exception? _stopped;

    internal bool IsStopped
    {
        get { lock (_sync) return _stopped is not null; }
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        for (var attempt = 1; ; attempt++)
        {
            await WaitForServerAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsTransient(error))
            {
                var rateLimited = error is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests };
                var retryAfter = (error as DownloadHttpException)?.RetryAfter;
                var delay = TimeSpan.FromSeconds(rateLimited ? 5 * attempt : attempt);
                if (retryAfter > delay)
                    delay = retryAfter.Value;

                lock (_sync)
                {
                    if (delay > MaximumServerDelay || (rateLimited && attempt == MaximumAttempts))
                        _stopped = error;
                    else if (rateLimited || retryAfter.HasValue)
                    {
                        var resumeAt = _time.GetUtcNow() + delay;
                        if (resumeAt > _resumeAt)
                            _resumeAt = resumeAt;
                    }
                }

                if (attempt == MaximumAttempts || IsStopped)
                    throw;
                if (!rateLimited && !retryAfter.HasValue)
                    await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitForServerAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TimeSpan remaining;
            lock (_sync)
            {
                if (_stopped is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_stopped).Throw();
                remaining = _resumeAt - _time.GetUtcNow();
            }
            if (remaining <= TimeSpan.Zero)
                return;
            await Task.Delay(remaining, _time, token).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(Exception error) => error switch
    {
        HttpRequestException http => http.StatusCode is null or HttpStatusCode.RequestTimeout or
            HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout,
        IncompleteDownloadException or OperationCanceledException or TimeoutException => true,
        HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
        _ => false
    };
}
