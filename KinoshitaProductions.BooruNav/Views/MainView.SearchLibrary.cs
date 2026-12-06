using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.ViewModels;

namespace KinoshitaProductions.BooruNav.Views;

public sealed record SearchLibraryItem(string Query, string Action, string ActionLabel);

public partial class MainView
{
    private BooruSite? _searchLibrarySite;
    private bool _updatingSearchLibrary;
    private bool _openingSearchLibrary;
    private IInputElement? _focusBeforeSearchLibrary;

    private async void OnOpenSearchLibrary(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { } model || _searchLibrarySite is not null || _openingSearchLibrary)
            return;
        if (Classes.Contains("phone"))
        {
            MobileGalleryOptionsButton.Flyout?.Hide();
            MobileGalleryOptionsButton.Focus();
        }
        _openingSearchLibrary = true;
        DismissTagSuggestions();
        try
        {
            await model.InitializeSearchLibraryAsync();
            var launcher = Classes.Contains("phone") ? MobileGalleryOptionsButton : OpenSearchLibraryButton;
            if (Gallery != model || !launcher.IsEffectivelyEnabled || !launcher.IsEffectivelyVisible)
                return;
            _searchLibrarySite = model.ActiveSite;
            _focusBeforeSearchLibrary = TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement();
            SearchLibrarySite.Text = _searchLibrarySite.Name;
            SearchLibrarySection.SelectedIndex = 0;
            SearchLibraryError.IsVisible = false;
            RefreshSearchLibrary();
            GallerySurface.IsEnabled = false;
            SearchLibraryOverlay.IsVisible = true;
            SearchLibraryPanel.Focus();
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to open search library: {0}", error.GetType().Name);
            model.ActionMessage = LocalizationService.Instance.Get("SearchLibrary_LoadFailed");
        }
        finally { _openingSearchLibrary = false; }
    }

    private void OnSearchLibrarySectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_searchLibrarySite is not null)
            RefreshSearchLibrary();
    }

    private void RefreshSearchLibrary()
    {
        if (Gallery is not { } model || _searchLibrarySite is not { } site)
            return;
        var text = LocalizationService.Instance;
        var saved = model.GetSavedSearches(site.Id).ToHashSet(StringComparer.Ordinal);
        var showHistory = SearchLibrarySection.SelectedIndex == 1;
        var recent = model.GetRecentSearches(site.Id);
        var query = model.Query?.Trim() ?? "";
        var entries = (showHistory ? recent : model.GetSavedSearches(site.Id))
            .Select(entry => saved.Contains(entry)
                ? new SearchLibraryItem(entry, "×", text.Get("SearchLibrary_Remove"))
                : new SearchLibraryItem(entry, "+", text.Get("SearchLibrary_SaveCurrent")))
            .ToArray();

        SearchLibraryEntries.ItemsSource = entries;
        SearchLibraryEmpty.IsVisible = entries.Length == 0;
        SearchLibraryEmpty.Text = text.Get(showHistory ? "SearchLibrary_RecentEmpty" : "SearchLibrary_SavedEmpty");
        SaveCurrentSearchButton.IsVisible = !showHistory;
        SaveCurrentSearchButton.IsEnabled = query.Length > 0;
        SaveCurrentSearchButton.Content = text.Get(saved.Contains(query) ? "SearchLibrary_RemoveCurrent" : "SearchLibrary_SaveCurrent");
        SearchHistoryEnabledToggle.IsVisible = showHistory;
        SearchHistoryEnabledToggle.IsChecked = model.IsSearchHistoryEnabled;
        ClearSearchHistoryButton.IsVisible = showHistory;
        ClearSearchHistoryButton.IsEnabled = model.HasSearchHistory;
    }

    private async void OnSaveCurrentSearch(object? sender, RoutedEventArgs e)
    {
        if (Gallery is { Query: { } query } model && _searchLibrarySite is { } site && !string.IsNullOrWhiteSpace(query))
            await UpdateSearchLibraryAsync(() => model.ToggleSavedSearchAsync(site.Id, query));
    }

    private async void OnToggleLibraryEntry(object? sender, RoutedEventArgs e)
    {
        if (Gallery is { } model && _searchLibrarySite is { } site &&
            sender is Button { DataContext: SearchLibraryItem { Query: { } query } })
            await UpdateSearchLibraryAsync(() => model.ToggleSavedSearchAsync(site.Id, query));
    }

    private async void OnSearchHistoryToggle(object? sender, RoutedEventArgs e)
    {
        if (Gallery is { } model)
            await UpdateSearchLibraryAsync(() => model.SetSearchHistoryEnabledAsync(SearchHistoryEnabledToggle.IsChecked == true));
    }

    private async void OnClearSearchHistory(object? sender, RoutedEventArgs e)
    {
        if (Gallery is { } model)
            await UpdateSearchLibraryAsync(model.ClearSearchHistoryAsync);
    }

    private async Task UpdateSearchLibraryAsync(Func<Task> update)
    {
        if (_updatingSearchLibrary)
            return;
        _updatingSearchLibrary = true;
        SearchLibraryPanel.IsEnabled = false;
        SearchLibraryError.IsVisible = false;
        try { await update(); }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to update search library: {0}", error.GetType().Name);
            SearchLibraryError.Text = LocalizationService.Instance.Get(error is ArgumentException
                ? "SearchLibrary_Invalid" : "SearchLibrary_SaveFailed");
            SearchLibraryError.IsVisible = true;
        }
        finally
        {
            _updatingSearchLibrary = false;
            SearchLibraryPanel.IsEnabled = true;
            RefreshSearchLibrary();
            SearchLibraryPanel.Focus();
        }
    }

    private async void OnRunLibrarySearch(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { } model || _searchLibrarySite is not { } site ||
            sender is not Button { DataContext: SearchLibraryItem { Query: { } query } })
            return;
        if (!CloseSearchLibrary())
            return;
        if (model.ActiveSite.Id != site.Id)
        {
            await Task.WhenAll(SwitchBooruAsync(site, query), RecordSubmittedSearchAsync(model, site.Id, query));
            return;
        }
        model.Query = query;
        await SearchAsync();
    }

    private async void OnSavePreviewTag(object? sender, RoutedEventArgs e)
    {
        if (Gallery is not { SelectedPost: { } post } model || sender is not MenuItem { CommandParameter: string tag })
            return;
        var text = LocalizationService.Instance;
        if (!model.Sites.Any(site => site.Id == post.SiteId))
        {
            model.ActionMessage = text.Get("Booru_SourceRemoved");
            return;
        }
        try
        {
            await model.InitializeSearchLibraryAsync();
            if (!model.GetSavedSearches(post.SiteId).Contains(tag, StringComparer.Ordinal))
                await model.ToggleSavedSearchAsync(post.SiteId, tag);
            model.ActionMessage = text.Get("SearchLibrary_TagSaved");
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to save preview tag: {0}", error.GetType().Name);
            model.ActionMessage = text.Get("SearchLibrary_SaveFailed");
        }
    }

    private static async Task RecordSubmittedSearchAsync(MainViewModel model, string siteId, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return;
        try
        {
            await model.InitializeSearchLibraryAsync();
            if (model.IsSearchHistoryEnabled)
                await model.RecordSearchAsync(siteId, query);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to record search: {0}", error.GetType().Name);
        }
    }

    private void OnCloseSearchLibrary(object? sender, RoutedEventArgs e) => CloseSearchLibrary();

    private bool CloseSearchLibrary()
    {
        if (!SearchLibraryOverlay.IsVisible || _updatingSearchLibrary)
            return false;
        SearchLibraryOverlay.IsVisible = false;
        GallerySurface.IsEnabled = true;
        _searchLibrarySite = null;
        if (_focusBeforeSearchLibrary?.Focus() != true)
            (Classes.Contains("phone") ? MobileGalleryOptionsButton : OpenSearchLibraryButton).Focus();
        _focusBeforeSearchLibrary = null;
        return true;
    }
}
