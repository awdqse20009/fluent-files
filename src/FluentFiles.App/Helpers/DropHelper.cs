using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Operations;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace FluentFiles.App.Helpers;

/// <summary>Общая логика drag-and-drop: внутренний формат путей + совместимость с CF_HDROP/StorageItems Проводника.</summary>
public static class DropHelper
{
    public const string PathsFormat = "FluentFiles.Paths";

    public static bool CanAccept(DragEventArgs e)
    {
        try
        {
            return e.DataView.Contains(PathsFormat) || e.DataView.Contains(StandardDataFormats.StorageItems);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> GetInternalPaths(DragEventArgs e)
    {
        try
        {
            if (!e.DataView.Contains(PathsFormat))
            {
                return Array.Empty<string>();
            }

            if (e.DataView.Properties.TryGetValue(PathsFormat, out var value) && value is string text)
            {
                return SplitPaths(text);
            }
        }
        catch (Exception)
        {
            // Свойства недоступны — пути будут прочитаны асинхронно в Drop.
        }

        return Array.Empty<string>();
    }

    public static async Task<(IReadOnlyList<string> Paths, bool Internal)> GetPathsAsync(DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(PathsFormat))
            {
                var internalPaths = GetInternalPaths(e);
                if (internalPaths.Count == 0)
                {
                    var data = await e.DataView.GetDataAsync(PathsFormat);
                    if (data is string text)
                    {
                        internalPaths = SplitPaths(text);
                    }
                }

                if (internalPaths.Count > 0)
                {
                    return (internalPaths, true);
                }
            }

            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var paths = items.Select(item => item.Path).Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
                return (paths, false);
            }
        }
        catch (Exception)
        {
            // Буфер drag-and-drop мог быть уже недоступен.
        }

        return (Array.Empty<string>(), false);
    }

    public static void EnqueueDrop(AppServices services, IReadOnlyList<string> paths, string targetDirectory, bool internalDrop)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var existing = paths
            .Where(p => services.FileSystem.FileExists(p) || services.FileSystem.DirectoryExists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0)
        {
            return;
        }

        var sameVolume = existing.All(p => services.FileSystem.IsSameVolume(p, targetDirectory));
        var move = internalDrop && sameVolume;

        services.OperationQueue.Enqueue(move
            ? FileOperationRequest.Move(existing, targetDirectory)
            : FileOperationRequest.Copy(existing, targetDirectory));
    }

    private static IReadOnlyList<string> SplitPaths(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 0)
            .ToList();
}
