using System;

namespace KinoshitaProductions.BooruNav.Gallery;

public sealed record ImageRequest(Uri Url, Uri? Fallback = null, int Width = 0, int Height = 0, bool AnimateGif = false);
