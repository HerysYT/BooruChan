using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private void PlacePhonePreviewActions(bool phone)
    {
        var restoreFocus = PreviousPostButton.IsFocused ? PreviousPostButton :
            NextPostButton.IsFocused ? NextPostButton :
            DownloadButton.IsFocused ? DownloadButton :
            FavoriteButton.IsFocused ? FavoriteButton :
            PreviewOptionsButton.IsFocused ? PreviewOptionsButton : null;
        PreviewOptionsButton.Flyout?.Hide();
        if (phone)
        {
            DesktopPreviewNavigation.Children.Remove(PreviousPostButton);
            DesktopPreviewNavigation.Children.Remove(NextPostButton);
            PreviewActions.Children.Remove(DownloadButton);
            PreviewActions.Children.Remove(FavoriteButton);
            PreviewActions.Children.Remove(PreviewOptionsButton);
            var actions = new[] { PreviousPostButton, DownloadButton, FavoriteButton, NextPostButton };
            for (var column = 0; column < actions.Length; column++)
            {
                var action = actions[column];
                action.Margin = default;
                Grid.SetColumn(action, column);
                PhonePreviewActions.Children.Add(action);
            }
            DockPanel.SetDock(PreviewOptionsButton, Dock.Right);
            PreviewOptionsButton.Margin = new Thickness(4, 0, 0, 0);
            PostPreviewHeader.Children.Insert(0, PreviewOptionsButton);
        }
        else
        {
            PhonePreviewActions.Children.Remove(PreviousPostButton);
            PhonePreviewActions.Children.Remove(NextPostButton);
            PhonePreviewActions.Children.Remove(DownloadButton);
            PhonePreviewActions.Children.Remove(FavoriteButton);
            PostPreviewHeader.Children.Remove(PreviewOptionsButton);
            DesktopPreviewNavigation.Children.Add(PreviousPostButton);
            DesktopPreviewNavigation.Children.Add(NextPostButton);
            DownloadButton.Margin = new Thickness(0, 0, 6, 0);
            FavoriteButton.Margin = new Thickness(0, 0, 6, 0);
            PreviewOptionsButton.Margin = default;
            PreviewActions.Children.Insert(0, DownloadButton);
            PreviewActions.Children.Insert(1, FavoriteButton);
            PreviewActions.Children.Add(PreviewOptionsButton);
        }
        PreviewPhoneOnlyOptions.IsVisible = phone;
        if (PreviewOptionsButton.Flyout is Flyout options)
            options.Placement = phone ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.TopEdgeAlignedRight;
        if (restoreFocus is not null)
            Dispatcher.UIThread.Post(() => restoreFocus.Focus(), DispatcherPriority.Loaded);
    }

    private void OnOpenPhoneBulkDownloads(object? sender, RoutedEventArgs e)
    {
        MobileGalleryOptionsButton.Flyout?.Hide();
        Dispatcher.UIThread.Post(() =>
        {
            if (MobileGalleryOptionsButton.IsEffectivelyVisible)
                BulkDownloadButton.Flyout?.ShowAt(MobileGalleryOptionsButton);
        }, DispatcherPriority.Loaded);
    }

    private void OnPhoneOpenImage(object? sender, RoutedEventArgs e)
    {
        PreviewOptionsButton.Flyout?.Hide();
        OnOpenImage(sender, e);
    }

    private void OnPhoneOpenPost(object? sender, RoutedEventArgs e)
    {
        PreviewOptionsButton.Flyout?.Hide();
        OnOpenPost(sender, e);
    }

    private bool TryCloseGalleryPopup()
    {
        if (MobileGalleryOptionsButton.Flyout is { IsOpen: true } menu)
            menu.Hide();
        else if (BulkDownloadButton.Flyout is { IsOpen: true } downloads)
            downloads.Hide();
        else if (RatingButton.Flyout is { IsOpen: true } ratings)
            ratings.Hide();
        else
            return false;
        return true;
    }
}
