using FluentFiles.App.Interop;
using FluentFiles.Core.FileSystem;

namespace FluentFiles.App.Services;

public sealed record RecycleBinItem(
    string Name,
    string OriginalPath,
    string ActualPath,
    long Size,
    bool IsFolder,
    DateTime? DateDeleted,
    string? DeletedFrom);

public interface IRecycleBinService
{
    Task<IReadOnlyList<RecycleBinItem>> ListAsync(CancellationToken cancellationToken = default);

    Task RestoreAsync(RecycleBinItem item, CancellationToken cancellationToken = default);

    Task DeletePermanentlyAsync(RecycleBinItem item, CancellationToken cancellationToken = default);

    Task EmptyAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Корзина через COM-объект Shell.Application (пространство имён 10). Все вызовы выполняются
/// на отдельном STA-потоке, так как объекты оболочки apartment-bound.
/// </summary>
public sealed class RecycleBinService : IRecycleBinService
{
    private static readonly string[] RestoreKeywords =
    {
        "restore", "восстанов", "wiederherstellen", "restaurer", "restaurar", "ripristina",
        "przywróć", "przywroc", "herstellen", "还原", "復元", "복원"
    };

    private static readonly string[] DeleteKeywords =
    {
        "delete", "удал", "löschen", "loschen", "supprimer", "eliminar", "verwijder",
        "usuń", "usun", "删除", "削除", "삭제"
    };

    private static readonly string[] ExcludedKeywords =
    {
        "propert", "свойств", "cut", "вырезать", "ausschneiden", "couper", "cortar"
    };

    public Task<IReadOnlyList<RecycleBinItem>> ListAsync(CancellationToken cancellationToken = default)
    {
        return RunStaAsync(() =>
        {
            dynamic shell = CreateShell();
            dynamic folder = shell.NameSpace(10);
            dynamic items = folder.Items();
            var count = (int)items.Count;
            var result = new List<RecycleBinItem>(count);

            for (var i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    var name = (string)item.Name;
                    var actualPath = (string)item.Path;
                    var size = (long)item.Size;
                    var isFolder = (bool)item.IsFolder;
                    var deleted = TryGetDate(item, "System.Recycle.DateDeleted");
                    var deletedFrom = TryGetString(item, "System.Recycle.DeletedFrom");
                    var original = !string.IsNullOrWhiteSpace(deletedFrom) ? Path.Combine(deletedFrom!, name) : actualPath;
                    result.Add(new RecycleBinItem(name, original, actualPath, size, isFolder, deleted, deletedFrom));
                }
                catch (Exception)
                {
                    // Отдельный повреждённый элемент корзины не должен ломать весь список.
                }
            }

            return (IReadOnlyList<RecycleBinItem>)result;
        }, cancellationToken);
    }

    public Task RestoreAsync(RecycleBinItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return RunStaAsync(() =>
        {
            dynamic target = FindItem(item);
            var verb = FindVerb(target, RestoreKeywords, allowFallback: true);
            if (verb == null)
            {
                throw new FileSystemException(
                    FileSystemErrorKind.Unknown,
                    item.OriginalPath,
                    "Не удалось найти команду восстановления для этого элемента корзины.");
            }

            target.InvokeVerb(verb);
            return true;
        }, cancellationToken);
    }

    public Task DeletePermanentlyAsync(RecycleBinItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return RunStaAsync(() =>
        {
            dynamic target = FindItem(item);
            var verb = FindVerb(target, DeleteKeywords, allowFallback: false);
            if (verb == null)
            {
                throw new FileSystemException(
                    FileSystemErrorKind.Unknown,
                    item.OriginalPath,
                    "Не удалось найти команду удаления для этого элемента корзины.");
            }

            target.InvokeVerb(verb);
            return true;
        }, cancellationToken);
    }

    public Task EmptyAsync(CancellationToken cancellationToken = default)
    {
        return RunStaAsync(() =>
        {
            var hr = NativeMethods.SHEmptyRecycleBinW(
                IntPtr.Zero,
                null,
                NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);
            if (hr < 0)
            {
                throw new FileSystemException(
                    FileSystemErrorKind.Unknown,
                    null,
                    $"Не удалось очистить корзину (код 0x{hr:X8}).");
            }

            return true;
        }, cancellationToken);
    }

    private static dynamic CreateShell()
    {
        var type = Type.GetTypeFromProgID("Shell.Application")
                   ?? throw new FileSystemException(FileSystemErrorKind.NotSupported, null, "Оболочка Windows недоступна.");
        return Activator.CreateInstance(type)
               ?? throw new FileSystemException(FileSystemErrorKind.NotSupported, null, "Не удалось создать объект оболочки Windows.");
    }

    private static dynamic FindItem(RecycleBinItem item)
    {
        dynamic shell = CreateShell();
        dynamic folder = shell.NameSpace(10);
        dynamic items = folder.Items();
        var count = (int)items.Count;

        for (var i = 0; i < count; i++)
        {
            dynamic candidate = items.Item(i);
            string path;
            try
            {
                path = (string)candidate.Path;
            }
            catch (Exception)
            {
                continue;
            }

            if (string.Equals(path, item.ActualPath, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new FileSystemException(FileSystemErrorKind.NotFound, item.OriginalPath, "Элемент не найден в корзине. Возможно, он уже восстановлен или удалён.");
    }

    private static string? FindVerb(dynamic target, string[] keywords, bool allowFallback)
    {
        dynamic verbs = target.Verbs();
        var count = (int)verbs.Count;
        string? fallback = null;

        for (var i = 0; i < count; i++)
        {
            dynamic verb = verbs.Item(i);
            var rawName = (string?)verb.Name;
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            var clean = rawName!.Replace("&", string.Empty).Trim();
            var lower = clean.ToLowerInvariant();

            if (keywords.Any(k => lower.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                return rawName;
            }

            if (allowFallback && fallback == null && !ExcludedKeywords.Any(k => lower.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                fallback = rawName;
            }
        }

        return allowFallback ? fallback : null;
    }

    private static DateTime? TryGetDate(dynamic item, string propertyName)
    {
        try
        {
            object? value = item.ExtendedProperty(propertyName);
            return value switch
            {
                DateTime date => date,
                DateTimeOffset offset => offset.LocalDateTime,
                _ => null
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TryGetString(dynamic item, string propertyName)
    {
        try
        {
            object? value = item.ExtendedProperty(propertyName);
            return value as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Task<T> RunStaAsync<T>(Func<T> func, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "FluentFiles.ShellSta"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task.WaitAsync(cancellationToken);
    }
}
