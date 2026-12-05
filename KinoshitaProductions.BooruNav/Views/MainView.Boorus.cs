using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using KinoshitaProductions.BooruNav.Boorus;
using KinoshitaProductions.BooruNav.Controls;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.ViewModels;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private bool _applyingBooruEdit;
    private MainViewModel? _ratingModel;
    private readonly RatingPicker _toolbarRatings = new() { Name = "ToolbarRatings" };

    private void InitializeRatingPicker()
    {
        _toolbarRatings.SelectionChanged += OnRatingSelectionChanged;
        RatingButton.Flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel
            {
                MinWidth = 190, Spacing = 8,
                Children =
                {
                    new TextBlock { Text = LocalizationService.Instance.Get("Booru_RatingHint"), FontWeight = FontWeight.SemiBold },
                    _toolbarRatings
                }
            }
        };
    }

    private void ObserveRatingModel(MainViewModel? model)
    {
        if (_ratingModel is not null)
            _ratingModel.PropertyChanged -= OnRatingModelChanged;
        _ratingModel = model;
        if (model is null)
            return;

        model.PropertyChanged += OnRatingModelChanged;
        SyncRatingPicker(model.ActiveSite);
    }

    private void OnRatingModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is MainViewModel model && e.PropertyName == nameof(MainViewModel.ActiveSite))
            SyncRatingPicker(model.ActiveSite);
    }

    private void SyncRatingPicker(BooruSite site)
    {
        _toolbarRatings.SetState(ContentRatings.Available(site), ContentRatings.GetSelection(site));
        RatingSummary.Text = RatingPicker.Summarize(site);
        AutomationProperties.SetName(RatingButton, LocalizationService.Instance.Get("Booru_RatingLabel") + " · " + RatingSummary.Text);
    }

    private async void OnBooruSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_applyingBooruEdit && Gallery is { IsInitializingBoorus: false } model &&
            e.AddedItems.OfType<BooruSite>().LastOrDefault() is { } site && site.Id != model.ActiveSite.Id)
            await SwitchBooruAsync(site);
    }

    private async Task SwitchBooruAsync(BooruSite site, string? query = null)
    {
        if (Gallery is not { } model)
            return;

        await SwitchTabAsync(false);
        ResetBooruScroll();
        await model.ActivateBooruAsync(site, query);
    }

    private void ResetBooruScroll()
    {
        ++_tabChange;
        _exploreAnchor = 0;
        DismissTagSuggestions();
        CancelThumbnailPrefetch();
        GalleryScroll.Offset = default;
    }

    private async void OnRatingSelectionChanged(ContentRatingFilter selection)
    {
        if (_applyingBooruEdit || Gallery is not { CanFilterRatings: true, IsFavoritesView: false } model)
            return;

        ResetBooruScroll();
        await model.SetRatingsAsync(selection);
    }

    private async void OnAddBooru(object? sender, RoutedEventArgs e) => await EditBooruAsync(null);

    private async void OnManageBooru(object? sender, RoutedEventArgs e)
    {
        if (Gallery is { CanConfigureBooru: true } model)
            await EditBooruAsync(model.ActiveSite);
    }

    private async Task EditBooruAsync(BooruSite? original)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || Gallery is not { } model || _mobileBooruEditorOpen)
            return;

        var text = LocalizationService.Instance;
        var isDefault = original is not null && BooruSite.IsDefault(original.Id);
        var showCredentials = original?.Id == BooruSite.Gelbooru.Id || !string.IsNullOrEmpty(original?.UserId) ||
            model.RequiresCredentials;
        var title = text.Get(original is null ? "Booru_Add" : "Booru_Settings");
        var owner = topLevel as Window;
        var screen = owner?.Screens.ScreenFromWindow(owner);
        var dialog = owner is null ? null : new Window
        {
            Title = title, Width = 470, Height = showCredentials ? 750 : 610, CanResize = false,
            MaxHeight = screen is null ? 750 : Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 60, 240, 750),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = ThemeVariant.Dark, Background = Brush.Parse("#20202C")
        };
        var fields = new StackPanel { Spacing = 11 };
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(22), RowSpacing = 12 };
        content.Children.Add(new ScrollViewer
        {
            Content = fields, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        if (dialog is not null)
            dialog.Content = content;
        fields.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeight.SemiBold });

        var name = new TextBox { Name = "BooruNameInput", Text = original?.Name, MaxLength = 54, IsReadOnly = isDefault };
        var address = new TextBox { Name = "BooruAddressInput", Text = original?.BaseUri.AbsoluteUri,
            PlaceholderText = "https://exemplo.org", MaxLength = 300, IsReadOnly = isDefault };
        var kind = new ComboBox
        {
            Name = "BooruEngineInput", ItemsSource = new[] { text.Get("Booru_Dapi"), "Danbooru" },
            SelectedIndex = original?.Engine == BooruEngine.Danbooru ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !isDefault
        };
        AddField(fields, text.Get("Booru_Name"), name);
        AddField(fields, text.Get("Booru_Address"), address);
        AddField(fields, text.Get("Booru_Engine"), kind);

        var rating = new RatingPicker { Name = "BooruRatingInput" };
        AddField(fields, text.Get("Booru_RatingHint"), rating);
        var availableRatings = ContentRatingFilter.None;
        void UpdateRatings()
        {
            var engine = kind.SelectedIndex == 1 ? BooruEngine.Danbooru : BooruEngine.Dapi;
            var uri = BooruSite.TryParseBaseUri(address.Text ?? "", out var parsed) ? parsed : new Uri("https://example.invalid/");
            var available = ContentRatings.Available(new BooruSite("", uri, engine));
            var selected = availableRatings == ContentRatingFilter.None
                ? original is null ? available : ContentRatings.GetSelection(original)
                : rating.Selection == availableRatings ? available : rating.Selection & available;
            availableRatings = available;
            rating.SetState(available, selected);
        }
        kind.SelectionChanged += (_, _) => UpdateRatings();
        address.TextChanged += (_, _) => UpdateRatings();
        UpdateRatings();

        var identity = new TextBox { Name = "BooruUserInput", Text = original?.UserId, MaxLength = 100 };
        var key = new TextBox { Name = "BooruKeyInput", Text = original?.ApiKey, PasswordChar = '●', MaxLength = 300 };
        var credentials = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var combined = new TextBox
        {
            Name = "BooruCombinedInput", PasswordChar = '●', MaxLength = 4900,
            PlaceholderText = "&api_key=…&user_id=…"
        };
        var combinedFields = new StackPanel();
        AddField(combinedFields, text.Get("Booru_CombinedCredentials"), combined);
        credentials.Children.Add(combinedFields);
        var userLabel = AddField(credentials, text.Get("Booru_UserId"), identity);
        AddField(credentials, text.Get("Booru_ApiKey"), key);
        void UpdateUserLabel()
        {
            userLabel.Text = text.Get(kind.SelectedIndex == 1 ? "Booru_Login" : "Booru_UserId");
            AutomationProperties.SetName(identity, userLabel.Text);
            combinedFields.IsVisible = kind.SelectedIndex == 0 && original?.Engine != BooruEngine.Nozomi;
            if (!combinedFields.IsVisible)
                combined.Text = null;
        }
        kind.SelectionChanged += (_, _) => UpdateUserLabel();
        UpdateUserLabel();

        if (!BooruCatalogStore.CanPersistApiKeys)
            credentials.Children.Add(new TextBlock { Text = text.Get("Booru_CredentialsSessionOnly"), TextWrapping = TextWrapping.Wrap });

        if (original?.Id == BooruSite.Gelbooru.Id)
        {
            var getKey = new Button { Content = text.Get("Booru_GelbooruAccount") };
            getKey.Click += async (_, _) =>
            {
                try { await topLevel.Launcher.LaunchUriAsync(new Uri("https://gelbooru.com/index.php?page=account&s=options")); }
                catch (Exception) { }
            };
            credentials.Children.Add(getKey);
        }
        var authentication = new Expander { Header = text.Get("Booru_Authentication"), Content = credentials,
            IsExpanded = showCredentials };
        authentication.Expanded += (_, _) => { if (dialog is not null) dialog.Height = 750; };
        authentication.Collapsed += (_, _) => { if (dialog is not null) dialog.Height = 610; };
        fields.Children.Add(authentication);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#E4C8F0") };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var credentialAddress = original?.BaseUri;
        address.TextChanged += (_, _) =>
        {
            if (BooruSite.TryParseBaseUri(address.Text ?? "", out var uri))
                ClearPreviousCredentials(uri);
        };

        bool ClearPreviousCredentials(Uri uri)
        {
            var addressChanged = credentialAddress is not null && credentialAddress != uri;
            credentialAddress = uri;
            if (!addressChanged || (string.IsNullOrWhiteSpace(identity.Text) && string.IsNullOrWhiteSpace(key.Text) &&
                string.IsNullOrWhiteSpace(combined.Text)))
                return false;

            identity.Text = null;
            key.Text = null;
            combined.Text = null;
            status.Text = text.Get("Booru_AddressChanged");
            return true;
        }

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var remove = new Button { Name = "BooruRemoveButton", Content = text.Get("Booru_Remove"), IsVisible = original is not null && !isDefault };
        var test = new Button { Name = "BooruTestButton", Content = text.Get("Booru_Test") };
        var cancel = new Button { Content = text.Get("Booru_Cancel"), IsCancel = true };
        var save = new Button { Name = "BooruSaveButton", Content = text.Get("Booru_Save"), IsDefault = true,
            Background = Brush.Parse("#76509A"), Foreground = Brushes.White };
        buttons.Children.Add(remove);
        buttons.Children.Add(test);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        foreach (var button in buttons.Children.OfType<Button>())
        {
            button.Margin = new Thickness(3);
            button.MinHeight = 44;
        }
        var footer = new StackPanel { Spacing = 8, Children = { status, buttons } };
        Grid.SetRow(footer, 1);
        content.Children.Add(footer);

        BooruSite? EditedSite()
        {
            if (string.IsNullOrWhiteSpace(name.Text) || !BooruSite.TryParseBaseUri(address.Text ?? "", out var uri))
            {
                status.Text = text.Get("Booru_InvalidSite");
                return null;
            }
            if (model.Sites.Any(item => item.Id == uri.AbsoluteUri && item.Id != original?.Id))
            {
                status.Text = text.Get("Booru_Duplicate");
                return null;
            }
            if (ClearPreviousCredentials(uri))
                return null;
            if (!string.IsNullOrWhiteSpace(combined.Text))
            {
                if (!DapiCredentials.TryParse(combined.Text, out var importedId, out var importedKey))
                {
                    status.Text = text.Get("Booru_InvalidCombinedCredentials");
                    combined.Focus();
                    return null;
                }
                identity.Text = importedId;
                key.Text = importedKey;
                combined.Text = null;
            }
            var userId = identity.Text?.Trim();
            var apiKey = key.Text?.Trim();
            if (string.IsNullOrEmpty(userId) != string.IsNullOrEmpty(apiKey))
            {
                status.Text = text.Get("Booru_BothCredentials");
                return null;
            }
            return new BooruSite(name.Text.Trim(), uri, kind.SelectedIndex == 1 ? BooruEngine.Danbooru : BooruEngine.Dapi,
                string.IsNullOrEmpty(userId) ? null : userId, string.IsNullOrEmpty(apiKey) ? null : apiKey)
            {
                VisibleRatings = rating.Selection
            };
        }

        using var lifetime = new CancellationTokenSource();
        var mobileResult = new TaskCompletionSource<BooruEdit?>();
        void CloseEditor(BooruEdit? result = null)
        {
            lifetime.Cancel();
            if (dialog is not null)
                dialog.Close(result);
            else
                mobileResult.TrySetResult(result);
        }
        if (dialog is not null)
            dialog.Closed += (_, _) => lifetime.Cancel();
        remove.Click += (_, _) => CloseEditor(new BooruEdit(null, true));
        cancel.Click += (_, _) => CloseEditor();
        save.Click += (_, _) =>
        {
            if (EditedSite() is { } site)
                CloseEditor(new BooruEdit(site, false));
        };
        test.Click += async (_, _) =>
        {
            if (EditedSite() is not { } site)
                return;
            test.IsEnabled = false;
            status.Text = text.Get("Booru_Testing");
            try
            {
                await model.TestBooruAsync(site, lifetime.Token);
                status.Text = text.Get("Booru_TestOk");
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (BooruAuthenticationException)
            {
                status.Text = string.Format(text.CurrentLanguage, text.Get("Booru_SignInRequired"), site.Name);
            }
            catch (Exception) { status.Text = text.Get("Booru_TestFailed"); }
            finally { test.IsEnabled = true; }
        };

        var result = dialog is not null
            ? await dialog.ShowDialog<BooruEdit?>(owner!)
            : await ShowMobileBooruEditorAsync(content, mobileResult, lifetime);
        if (result is null)
            return;
        await SwitchTabAsync(false);
        ResetBooruScroll();
        Task applying;
        _applyingBooruEdit = true;
        try
        {
            applying = result.Remove && original is not null
                ? model.RemoveBooruAsync(original.Id)
                : model.SaveBooruAsync(result.Site!, original?.Id);
        }
        finally { _applyingBooruEdit = false; }
        await applying;
    }

    private static TextBlock AddField(StackPanel fields, string label, Control control)
    {
        var title = new TextBlock { Text = label, FontWeight = FontWeight.SemiBold };
        AutomationProperties.SetName(control, label);
        fields.Children.Add(new StackPanel { Spacing = 4, Children = { title, control } });
        return title;
    }

    private sealed record BooruEdit(BooruSite? Site, bool Remove);
}
