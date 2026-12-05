using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KinoshitaProductions.BooruNav.Localization;
using KinoshitaProductions.BooruNav.Media;

namespace KinoshitaProductions.BooruNav.Views;

public sealed class DownloadHistoryView : UserControl
{
    private readonly StackPanel _entries = new() { Spacing = 8 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#FFB5BC"), IsVisible = false };
    private readonly Button _clear;
    private readonly Button _close;
    private readonly TextBlock _title;
    private DownloadHistoryStore? _store;
    public event EventHandler? Closed;

    public DownloadHistoryView()
    {
        var text = LocalizationService.Instance;
        _clear = new Button { Content = text.Get("DownloadHistory_Clear"), MinHeight = 44 };
        _close = new Button { Content = text.Get("DownloadHistory_Close"), MinHeight = 44 };
        _clear.Classes.Add("gallery-action");
        _close.Classes.Add("gallery-action");
        _clear.Click += async (_, _) => await ClearAsync();
        _close.Click += (_, _) => Close();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        _title = new TextBlock
        {
            Text = text.Get("DownloadHistory_Title"), FontSize = 21, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(_title);
        Grid.SetColumn(_close, 1);
        header.Children.Add(_close);
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(_error);
        footer.Children.Add(_clear);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12 };
        body.Children.Add(header);
        var scroll = new ScrollViewer
        {
            Content = _entries, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            MaxHeight = 440
        };
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);
        Grid.SetRow(footer, 2);
        body.Children.Add(footer);
        var background = new Grid { Background = Brush.Parse("#C015151C") };
        background.Children.Add(new Border
        {
            MaxWidth = 600, Margin = new Thickness(12), Padding = new Thickness(18), CornerRadius = new CornerRadius(12),
            Background = Brush.Parse("#20202C"), BorderBrush = Brush.Parse("#514560"), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Child = body
        });
        Content = background;
    }

    public async Task ShowAsync(DownloadHistoryStore store)
    {
        _store = store;
        var text = LocalizationService.Instance;
        _title.Text = text.Get("DownloadHistory_Title");
        _clear.Content = text.Get("DownloadHistory_Clear");
        _close.Content = text.Get("DownloadHistory_Close");
        IsVisible = true;
        _close.Focus();
        await ReloadAsync();
    }

    public void Close()
    {
        IsVisible = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ReloadAsync()
    {
        _entries.Children.Clear();
        _error.IsVisible = false;
        _clear.IsEnabled = false;
        if (_store is null) return;
        var text = LocalizationService.Instance;
        try
        {
            var entries = await _store.ReadAsync();
            if (entries.Count == 0)
                _entries.Children.Add(new TextBlock { Text = text.Get("DownloadHistory_Empty"), TextWrapping = TextWrapping.Wrap });
            foreach (var entry in entries)
            {
                var row = new StackPanel { Spacing = 4 };
                var title = entry.IsBulk ? text.Get("DownloadHistory_Bulk") : entry.FileName ?? text.Get("DownloadHistory_Single");
                row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(new TextBlock
                {
                    Text = entry.Source + " · " + entry.CompletedAt.ToLocalTime().ToString("g", text.CurrentLanguage),
                    FontSize = 12, Foreground = Brush.Parse("#D7C5E3"), TextWrapping = TextWrapping.Wrap
                });
                var state = text.Get("DownloadHistory_" + entry.Outcome);
                if (entry.IsBulk)
                    state += " · " + string.Format(text.CurrentLanguage, text.Get("DownloadHistory_Summary"), entry.Saved, entry.Skipped, entry.Failed);
                row.Children.Add(new TextBlock { Text = state, TextWrapping = TextWrapping.Wrap });
                _entries.Children.Add(new Border
                {
                    Background = Brush.Parse("#292736"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = row
                });
            }
            _clear.IsEnabled = entries.Count > 0;
        }
        catch
        {
            _error.Text = text.Get("DownloadHistory_LoadFailed");
            _error.IsVisible = true;
            _clear.IsEnabled = true;
        }
    }

    private async Task ClearAsync()
    {
        if (_store is null) return;
        _clear.IsEnabled = false;
        try
        {
            await _store.ClearAsync();
            await ReloadAsync();
        }
        catch
        {
            _error.Text = LocalizationService.Instance.Get("DownloadHistory_LoadFailed");
            _error.IsVisible = true;
            _clear.IsEnabled = true;
        }
    }
}
