using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;

namespace KinoshitaProductions.BooruNav.Views;

public sealed partial class TagRuleEditorItem(TagRule rule) : ObservableObject
{
    private static readonly IBrush NegativeBrush = Brush.Parse("#FFB5BC");
    private static readonly IBrush PositiveBrush = Brush.Parse("#A8E5C6");
    private static readonly IBrush DisabledBrush = Brush.Parse("#CDC4D4");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(Foreground))]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private TagRuleMode _mode = rule.Mode;

    public string Tag { get; } = rule.Tag;

    public string StateLabel => Mode switch
    {
        TagRuleMode.Negative => "− " + LocalizationService.Instance.Get("TagBlocks_Negative"),
        TagRuleMode.Positive => "+ " + LocalizationService.Instance.Get("TagBlocks_Positive"),
        _ => "○ " + LocalizationService.Instance.Get("TagBlocks_Disabled")
    };

    public string AccessibleName => $"{Tag} · {StateLabel}";

    public IBrush Foreground => Mode switch
    {
        TagRuleMode.Negative => NegativeBrush,
        TagRuleMode.Positive => PositiveBrush,
        _ => DisabledBrush
    };

    public TagRule ToRule() => new(Tag, Mode);
}
