using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace KinoshitaProductions.BooruNav.Media;

public static class VideoPlayback
{
    public static Func<Window, Uri, string, Task>? OpenHandler { get; set; }

    public static bool IsAvailable => OpenHandler != null;

    public static Task OpenAsync(Window owner, Uri uri, string title)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttps &&
                                  uri.Scheme != Uri.UriSchemeHttp && !uri.IsFile))
            throw new ArgumentException("O endereço do vídeo é inválido.", nameof(uri));

        return OpenHandler?.Invoke(owner, uri, title)
            ?? Task.FromException(new NotSupportedException("O player de vídeo não está disponível nesta plataforma."));
    }
}
