using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.Media;

public sealed class MediaDownloader
{
    private static readonly object CommitLock = new();
    private readonly HttpClient _client;

    public MediaDownloader(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task DownloadAsync(Uri source, string path, IProgress<double?>? progress = null,
        CancellationToken cancellationToken = default, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!source.IsAbsoluteUri || (source.Scheme != Uri.UriSchemeHttps && source.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException("O endereço do arquivo precisa usar HTTP ou HTTPS.", nameof(source));

        var destination = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(destination)!;
        if (string.IsNullOrEmpty(Path.GetFileName(destination)))
            throw new ArgumentException("Escolha um nome de arquivo para salvar.", nameof(path));

        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.PartialContent || response.Content.Headers.ContentRange != null)
            throw new InvalidDataException("O servidor retornou somente parte do arquivo. Tente baixar novamente.");

        // Encoded responses may be decoded by the configured HTTP handler before reaching this stream.
        var expectedLength = response.Content.Headers.ContentEncoding.Count == 0
            ? response.Content.Headers.ContentLength
            : null;
        var temporaryPath = Path.Combine(directory, $".boorunav-{Guid.NewGuid():N}.part");
        var ownsTemporaryFile = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsTemporaryFile = true;
                progress?.Report(expectedLength > 0 ? 0 : null);
                var buffer = new byte[81920];
                long received = 0;
                int lastPercentage = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                {
                    received += count;
                    if (expectedLength.HasValue && received > expectedLength.Value)
                        throw new InvalidDataException("O tamanho recebido não corresponde ao arquivo solicitado.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    if (progress is not null && expectedLength > 0)
                    {
                        int percentage = (int)(received * 100.0 / expectedLength.Value);
                        if (percentage > lastPercentage && percentage < 100)
                        {
                            progress.Report(percentage / 100.0);
                            lastPercentage = percentage;
                        }
                    }
                }

                if (received == 0)
                    throw new InvalidDataException("O servidor retornou um arquivo vazio.");
                if (expectedLength.HasValue && received != expectedLength.Value)
                    throw new InvalidDataException("O download foi interrompido antes de receber o arquivo completo.");
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            response.Dispose();
            // Report before committing so a failing observer cannot turn a completed replacement into a failure.
            progress?.Report(1);
            // Windows can deny concurrent replacements of the same destination, even with independent source files.
            lock (CommitLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, destination, overwrite);
            }
        }
        finally
        {
            if (ownsTemporaryFile)
            {
                // A cleanup failure must not replace the original network, disk, or cancellation exception.
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
