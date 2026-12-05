using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using KinoshitaProductions.BooruNav.Localization;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private bool _favoriteTransferActive;
    private static readonly FilePickerFileType FavoritesFileType = new("JSON") { Patterns = ["*.json"] };

    private async void OnExportFavorites(object? sender, RoutedEventArgs e)
    {
        if (_favoriteTransferActive || Gallery is not { CanTransferFavorites: true } model)
            return;
        var text = LocalizationService.Instance;
        _favoriteTransferActive = true;
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
                throw new IOException("File saving is unavailable.");
            using var snapshot = new MemoryStream();
            var count = await model.ExportFavoritesAsync(snapshot);
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = text.Get("Library_ExportFavorites"), SuggestedFileName = "BooruNav-favorites.json",
                DefaultExtension = "json", FileTypeChoices = [FavoritesFileType], ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            if (model.IsFavoritesStoragePath(file.TryGetLocalPath()))
            {
                model.ActionMessage = text.Get("Library_ExportFavoritesInternalPath");
                return;
            }
            await using (var stream = await file.OpenWriteAsync())
            {
                snapshot.Position = 0;
                await snapshot.CopyToAsync(stream);
                if (stream.CanSeek)
                    stream.SetLength(stream.Position);
                await stream.FlushAsync();
                model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Library_ExportedFavorites"), count);
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Unable to export favorites: {0}", ex.GetType().Name);
            model.ActionMessage = text.Get("Library_ExportFavoritesFailed");
        }
        finally { _favoriteTransferActive = false; }
    }

    private async void OnImportFavorites(object? sender, RoutedEventArgs e)
    {
        if (_favoriteTransferActive || Gallery is not { CanTransferFavorites: true } model)
            return;
        var text = LocalizationService.Instance;
        _favoriteTransferActive = true;
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
                throw new IOException("File opening is unavailable.");
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = text.Get("Library_ImportFavorites"), AllowMultiple = false, FileTypeFilter = [FavoritesFileType]
            });
            if (files.Count == 0)
                return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            var count = await model.ImportFavoritesAsync(stream);
            model.ActionMessage = string.Format(text.CurrentLanguage, text.Get("Library_ImportedFavorites"), count);
        }
        catch (InvalidDataException)
        {
            model.ActionMessage = text.Get("Library_ImportFavoritesInvalid");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Unable to import favorites: {0}", ex.GetType().Name);
            model.ActionMessage = text.Get("Library_ImportFavoritesFailed");
        }
        finally { _favoriteTransferActive = false; }
    }
}
