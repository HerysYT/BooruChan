using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KinoshitaProductions.BooruNav.Boorus;

namespace KinoshitaProductions.BooruNav.ViewModels;

public enum PostTagFilterMode { Neutral, Include, Block }

public partial class MainViewModel
{
    public PostTagFilterMode GetPostTagFilter(string siteId, string tag)
    {
        var terms = (Query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Any(term => term.Equals("-" + tag, StringComparison.OrdinalIgnoreCase)))
            return PostTagFilterMode.Block;
        var rule = _tagBlockState.GetEffectiveRule(siteId, tag);
        if (rule?.Mode == TagRuleMode.Negative)
            return PostTagFilterMode.Block;
        return terms.Any(term => term.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
            term.Equals("+" + tag, StringComparison.OrdinalIgnoreCase)) ? PostTagFilterMode.Include : PostTagFilterMode.Neutral;
    }

    public async Task<string> ApplyPostTagFiltersAsync(string siteId, IReadOnlyDictionary<string, PostTagFilterMode> changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteId);
        ArgumentNullException.ThrowIfNull(changes);
        var query = Query ?? "";
        var requested = new Dictionary<string, PostTagFilterMode>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, mode) in changes)
        {
            if (string.IsNullOrWhiteSpace(tag) || tag.StartsWith('+') || tag.StartsWith('-') ||
                tag.Any(char.IsWhiteSpace) || !Enum.IsDefined(mode))
                throw new ArgumentException("Invalid post tag filter.", nameof(changes));
            requested[tag.ToLowerInvariant()] = mode;
        }
        // Reuse the blacklist's size limits before any file operation.
        _ = TagBlockState.Empty.With([], siteId,
            requested.Keys.Select(tag => new TagRule(tag, TagRuleMode.Negative)).ToArray());
        if (requested.Count == 0)
            return query;

        await _tagBlocksGate.WaitAsync();
        IsSavingTagBlocks = true;
        try
        {
            var state = _tagBlockStore is null
                ? UpdatePostTagRules(_tagBlockState, siteId, requested)
                : await _tagBlockStore.UpdateAsync(current => UpdatePostTagRules(current, siteId, requested));
            _tagBlockState = state;
            _tagBlocksInitialized = true;
            ApplyTagBlocks();
        }
        finally
        {
            IsSavingTagBlocks = false;
            _tagBlocksGate.Release();
        }

        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(term => !requested.ContainsKey(term[0] is '+' or '-' ? term[1..] : term));
        return string.Join(' ', terms.Concat(requested.Where(pair => pair.Value == PostTagFilterMode.Include)
            .Select(pair => pair.Key)));
    }

    private static TagBlockState UpdatePostTagRules(TagBlockState state, string siteId,
        IReadOnlyDictionary<string, PostTagFilterMode> changes)
    {
        var global = state.GetRules().ToDictionary(rule => rule.Tag, StringComparer.OrdinalIgnoreCase);
        var local = state.GetRules(siteId).ToDictionary(rule => rule.Tag, StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var (tag, mode) in changes)
        {
            if (mode == PostTagFilterMode.Block)
            {
                if (local.GetValueOrDefault(tag)?.Mode != TagRuleMode.Negative)
                {
                    local[tag] = new TagRule(tag, TagRuleMode.Negative);
                    changed = true;
                }
                continue;
            }
            var inherited = global.GetValueOrDefault(tag);
            var current = local.GetValueOrDefault(tag) ?? inherited;
            if (current?.Mode != TagRuleMode.Negative)
                continue;
            if (inherited?.Mode == TagRuleMode.Negative)
                local[tag] = new TagRule(tag, TagRuleMode.Disabled);
            else
                local.Remove(tag);
            changed = true;
        }
        return changed ? state.With(state.GetRules(), siteId, local.Values.ToArray()) : state;
    }
}
