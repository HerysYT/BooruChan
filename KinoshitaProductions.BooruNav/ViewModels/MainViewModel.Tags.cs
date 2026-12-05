using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Nozomi;

namespace KinoshitaProductions.BooruNav.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _tagRequest;
    public IReadOnlyList<PostTagViewModel> SelectedTagItems { get; private set; } = [];
    public bool HasSelectedTagItems => SelectedTagItems.Count > 0;

    private void UpdateSelectedTags()
    {
        _tagRequest?.Cancel();
        _tagRequest?.Dispose();
        _tagRequest = null;
        var post = SelectedPost;
        SetSelectedTags(post, post?.TagCategories);
        if (post is null || _remote is null || !post.Tags.Any(tag => post.TagCategories?.ContainsKey(tag) != true) ||
            Sites.FirstOrDefault(site => site.Id == post.SiteId) is not { Engine: BooruEngine.Dapi } site)
            return;
        _tagRequest = new CancellationTokenSource();
        _ = LoadSelectedTagsAsync(post, site, _tagRequest.Token);
    }

    private async Task LoadSelectedTagsAsync(NozomiPost post, BooruSite site, CancellationToken token)
    {
        try
        {
            var categories = await _remote!.GetTagCategoriesAsync(site, post.Tags, token, post.Id);
            if (!token.IsCancellationRequested && ReferenceEquals(SelectedPost, post))
            {
                var merged = new Dictionary<string, TagCategory>(categories, StringComparer.Ordinal);
                if (post.TagCategories is { } stored)
                    foreach (var pair in stored)
                        merged[pair.Key] = pair.Value;
                SetSelectedTags(post, merged);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or
            InvalidDataException or JsonException or XmlException or ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // Tag metadata is optional. The post and its original tags remain usable when the tag API fails.
        }
    }

    private void SetSelectedTags(NozomiPost? post, IReadOnlyDictionary<string, TagCategory>? categories)
    {
        SelectedTagItems = (post?.Tags ?? []).Distinct(StringComparer.Ordinal)
            .Select(name => new PostTagViewModel(name, categories?.GetValueOrDefault(name) ?? TagCategory.Unknown))
            .OrderBy(tag => tag.Category == TagCategory.Artist ? 0 : tag.Category == TagCategory.Metadata ? 1 : 2)
            .ThenBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase).ThenBy(tag => tag.Name, StringComparer.Ordinal).ToArray();
        OnPropertyChanged(nameof(SelectedTagItems));
        OnPropertyChanged(nameof(HasSelectedTagItems));
    }
}
