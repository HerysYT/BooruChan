using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KinoshitaProductions.BooruNav.Media;
using KinoshitaProductions.BooruNav.Nozomi;
using KinoshitaProductions.BooruNav.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KinoshitaProductions.BooruNav.Views;

public partial class MainView
{
    private MainViewModel? _downloadStateModel;
    private Window? _downloadStateWindow;
    private string? _downloadStateFolder;
    private string? _downloadStateLocalPath;
    private CancellationTokenSource? _folderRead;
    private DateTime _lastFolderRead;
    private readonly HashSet<string> _filesAddedDuringRead = new(StringComparer.OrdinalIgnoreCase);

    private void ObserveDownloadFolderRefresh(MainViewModel? model)
    {
        if (_downloadStateModel is not null)
            _downloadStateModel.DownloadFolderRefreshRequested -= OnDownloadFolderRefreshRequested;
        if (_downloadStateWindow is not null)
            _downloadStateWindow.Activated -= OnDownloadFolderRefreshRequested;

        _folderRead?.Cancel();
        _folderRead = null;
        _downloadStateFolder = null;
        _downloadStateLocalPath = null;
        _downloadStateModel = model;
        _downloadStateWindow = model is null ? null : TopLevel.GetTopLevel(this) as Window;
        if (model is not null)
            model.DownloadFolderRefreshRequested += OnDownloadFolderRefreshRequested;
        if (_downloadStateWindow is not null)
            _downloadStateWindow.Activated += OnDownloadFolderRefreshRequested;
    }

    private void OnDownloadFolderRefreshRequested(object? sender, EventArgs e) => RefreshDownloadedFiles(force: true);

    private void UseDownloadFolder(IStorageFolder folder)
    {
        if (Gallery is not { } model) return;
        var identifier = folder.Path.AbsoluteUri;
        if (_downloadStateFolder == identifier)
        {
            RefreshDownloadedFiles();
            return;
        }

        _folderRead?.Cancel();
        _folderRead = null;
        _downloadStateFolder = identifier;
        _downloadStateLocalPath = UsesDocumentDownloadFolder ? null : folder.TryGetLocalPath();
        model.ReplaceDownloadedFiles(new DownloadFolderFiles());
        RefreshDownloadedFiles(force: true);
    }

    private void RefreshDownloadedFiles(bool force = false)
    {
        if (_downloadStateFolder is not { } identifier || _folderRead is not null ||
            !force && DateTime.UtcNow - _lastFolderRead < TimeSpan.FromSeconds(3) ||
            Gallery is not { } model)
            return;

        _ = ReadDownloadedFilesAsync(model, identifier, _downloadStateLocalPath);
    }

    private async Task ReadDownloadedFilesAsync(MainViewModel model, string identifier, string? localPath)
    {
        using var cancellation = new CancellationTokenSource();
        _folderRead = cancellation;
        _lastFolderRead = DateTime.UtcNow;
        _filesAddedDuringRead.Clear();
        try
        {
            DownloadFolderFiles files;
            if (localPath is not null)
                files = await DownloadFolderFiles.ReadLocalAsync(localPath, cancellation.Token);
            else
            {
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                var store = App.Services?.GetService<DownloadFolderStore>();
                if (storage is null || store is null) return;
                var folder = await store.RestoreAsync(storage);
                try
                {
                    if (folder is null || folder.Path.AbsoluteUri != identifier) return;
                    files = await DownloadFolderFiles.ReadAsync(folder, null, cancellation.Token);
                }
                finally { DownloadFileNames.Release(folder); }
            }

            if (_folderRead != cancellation || !ReferenceEquals(Gallery, model)) return;
            foreach (var name in _filesAddedDuringRead)
                files.Add(name);
            model.ReplaceDownloadedFiles(files);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (DirectoryNotFoundException)
        {
            if (_folderRead == cancellation && ReferenceEquals(Gallery, model))
                model.ReplaceDownloadedFiles(new DownloadFolderFiles());
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to read saved downloads: {0}", error.GetType().Name);
        }
        finally
        {
            if (_folderRead == cancellation) _folderRead = null;
        }
    }

    private void MarkDownloadPresent(string folderId, string fileName, NozomiPost? post = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => MarkDownloadPresent(folderId, fileName, post));
            return;
        }

        if (_downloadStateFolder != folderId || Gallery is not { } model) return;
        if (_folderRead is not null)
            _filesAddedDuringRead.Add(fileName);
        model.AddDownloadedFile(fileName, post);
    }
}
