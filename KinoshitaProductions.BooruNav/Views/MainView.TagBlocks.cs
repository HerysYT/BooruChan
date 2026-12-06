using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private BooruSite? _tagBlocksSite;
    private IInputElement? _focusBeforeTagBlocks;
    private readonly ObservableCollection<TagRuleEditorItem> _globalTagRules = [];
    private readonly ObservableCollection<TagRuleEditorItem> _siteTagRules = [];
    private ObservableCollection<TagRuleEditorItem> CurrentTagRules =>
        TagRuleScope.SelectedIndex == 1 ? _siteTagRules : _globalTagRules;

    private async void OnOpenTagBlocks(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { IsInitializingBoorus: false } model)
            return;
        if (Classes.Contains("phone"))
        {
            MobileGalleryOptionsButton.Flyout?.Hide();
            MobileGalleryOptionsButton.Focus();
        }
        try
        {
            await model.InitializeTagBlocksAsync();
            OpenTagBlocks(model.ActiveSite);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to open blocked tags: {0}", error.GetType().Name);
        }
    }

    private void OnQueuePreviewTagBlock(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { SelectedPost: { } post } model ||
            sender is not MenuItem { CommandParameter: string tag } item)
            return;

        if (item.Tag is "global")
        {
            OpenTagBlocks(model.ActiveSite, globalTag: tag);
            return;
        }
        var site = model.Sites.FirstOrDefault(source => source.Id == post.SiteId);
        if (site is not null)
            OpenTagBlocks(site, tag);
        else
            model.ActionMessage = LocalizationService.Instance.Get("Booru_SourceRemoved");
    }

    private void OpenTagBlocks(BooruSite site, string? siteTag = null, string? globalTag = null)
    {
        if (Gallery is not { } model || TagBlocksOverlay.IsVisible)
            return;

        _tagBlocksSite = site;
        _focusBeforeTagBlocks = TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement();
        var text = LocalizationService.Instance;
        SiteTagBlocksOption.Content = string.Format(text.CurrentLanguage, text.Get("TagBlocks_Site"), site.Name);
        LoadTagRules(_globalTagRules, model.GetTagRules(), globalTag);
        LoadTagRules(_siteTagRules, model.GetTagRules(site.Id), siteTag);
        TagRuleScope.SelectedIndex = siteTag is null ? 0 : 1;
        RefreshTagRuleList();
        TagRuleInput.Text = "";
        TagBlocksError.IsVisible = false;
        DismissTagSuggestions();
        GallerySurface.IsEnabled = false;
        TagBlocksOverlay.IsVisible = true;
        TagBlocksPanel.Focus();
    }

    private static void LoadTagRules(ObservableCollection<TagRuleEditorItem> entries, IReadOnlyList<TagRule> rules, string? extra)
    {
        entries.Clear();
        foreach (var rule in rules)
            entries.Add(new TagRuleEditorItem(rule));
        if (extra is not null)
            AddTagRule(entries, new TagRule(extra, TagRuleMode.Negative));
    }

    private static void AddTagRule(ObservableCollection<TagRuleEditorItem> entries, TagRule rule)
    {
        var existing = entries.FirstOrDefault(entry => string.Equals(entry.Tag, rule.Tag, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
            entries.Add(new TagRuleEditorItem(rule));
        else
            existing.Mode = rule.Mode;
    }

    private void OnTagRuleScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_tagBlocksSite is not null)
            RefreshTagRuleList();
    }

    private void RefreshTagRuleList()
    {
        TagRuleItems.ItemsSource = CurrentTagRules;
        TagRulesEmpty.IsVisible = CurrentTagRules.Count == 0;
    }

    private void OnAddTagRule(object? sender, RoutedEventArgs e)
    {
        if (AddPendingTagRules())
            TagRuleInput.Focus();
    }

    private void OnTagRuleInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        AddPendingTagRules();
    }

    private bool AddPendingTagRules()
    {
        try
        {
            foreach (var rule in TagBlockState.ParseRules(TagRuleInput.Text))
                AddTagRule(CurrentTagRules, rule);
            TagRuleInput.Text = "";
            TagBlocksError.IsVisible = false;
            RefreshTagRuleList();
            return true;
        }
        catch (ArgumentException)
        {
            ShowTagBlockError("TagBlocks_Invalid");
            return false;
        }
    }

    private void OnCycleTagRule(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TagRuleEditorItem entry })
            entry.Mode = entry.Mode switch
            {
                TagRuleMode.Negative => TagRuleMode.Positive,
                TagRuleMode.Positive => TagRuleMode.Disabled,
                _ => TagRuleMode.Negative
            };
    }

    private void OnRemoveTagRule(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TagRuleEditorItem entry })
        {
            CurrentTagRules.Remove(entry);
            RefreshTagRuleList();
        }
    }

    private void OnCancelTagBlocks(object? sender, RoutedEventArgs e) => CloseTagBlocks();

    private async void OnSaveTagBlocks(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { } model || _tagBlocksSite is not { } site || !SaveTagBlocksButton.IsEnabled)
            return;
        if (!string.IsNullOrWhiteSpace(TagRuleInput.Text) && !AddPendingTagRules())
            return;

        SetTagBlocksBusy(true);
        TagBlocksError.IsVisible = false;
        try
        {
            await model.SaveTagRulesAsync(_globalTagRules.Select(entry => entry.ToRule()).ToArray(), site.Id,
                _siteTagRules.Select(entry => entry.ToRule()).ToArray());
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        {
            ShowTagBlockError("TagBlocks_Invalid");
            return;
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to save blocked tags: {0}", error.GetType().Name);
            ShowTagBlockError("TagBlocks_SaveFailed");
            return;
        }
        finally
        {
            SetTagBlocksBusy(false);
        }
        CloseTagBlocks();
    }

    private void SetTagBlocksBusy(bool busy)
    {
        TagRuleEditor.IsEnabled = !busy;
        CancelTagBlocksButton.IsEnabled = !busy;
        SaveTagBlocksButton.IsEnabled = !busy;
        TagBlocksProgress.IsVisible = busy;
    }

    private void ShowTagBlockError(string key)
    {
        TagBlocksError.Text = LocalizationService.Instance.Get(key);
        TagBlocksError.IsVisible = true;
    }

    private void CloseTagBlocks()
    {
        if (!TagBlocksOverlay.IsVisible || !CancelTagBlocksButton.IsEnabled)
            return;

        TagBlocksOverlay.IsVisible = false;
        GallerySurface.IsEnabled = true;
        _tagBlocksSite = null;
        if (_focusBeforeTagBlocks?.Focus() != true)
            (Classes.Contains("phone") ? MobileGalleryOptionsButton : OpenTagBlocksButton).Focus();
        _focusBeforeTagBlocks = null;
    }
}
