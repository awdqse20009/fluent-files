using System.Globalization;
using System.Text;

namespace FluentFiles.Core.FileSystem;

/// <summary>Операции с путями Windows и форматирование значений для UI.</summary>
public static class PathUtil
{
    private static readonly char[] InvalidNameChars = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Приводит путь к абсолютному нормализованному виду (без завершающего '\' у не-корней).</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new FileSystemException(FileSystemErrorKind.InvalidName, path, "Путь не указан.");
        }

        var trimmed = path.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            throw new FileSystemException(FileSystemErrorKind.InvalidName, path, "Путь не указан.");
        }

        trimmed = trimmed.Replace('/', '\\');

        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            trimmed += "\\";
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (PathTooLongException ex)
        {
            throw new FileSystemException(FileSystemErrorKind.PathTooLong, path, inner: ex);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new FileSystemException(FileSystemErrorKind.InvalidName, path, inner: ex);
        }

        var root = Path.GetPathRoot(full) ?? string.Empty;
        if (full.Length > root.Length)
        {
            full = full.TrimEnd('\\');
        }

        return full;
    }

    /// <summary>Пытается нормализовать путь, не бросая исключений.</summary>
    public static bool TryNormalize(string? path, out string normalized)
    {
        try
        {
            normalized = Normalize(path);
            return true;
        }
        catch (FileSystemException)
        {
            normalized = string.Empty;
            return false;
        }
    }

    public static bool IsRoot(string path)
    {
        var full = SafeFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        return string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetParent(string path)
    {
        var full = SafeFullPath(path);
        if (IsRoot(full))
        {
            return null;
        }

        var parent = Path.GetDirectoryName(full.TrimEnd('\\'));
        if (string.IsNullOrEmpty(parent))
        {
            return null;
        }

        if (parent.Length == 2 && parent[1] == ':')
        {
            parent += "\\";
        }

        return parent;
    }

    public static string GetName(string path)
    {
        var trimmed = path.TrimEnd('\\');
        if (trimmed.Length == 0)
        {
            return path;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    /// <summary>Отображаемое имя: «Локальный диск (C:)» для корня диска, иначе последний сегмент.</summary>
    public static string GetDisplayName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var full = SafeFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        if (string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            if (full.Length >= 2 && full[1] == ':' && (root.Length == 3 || full.Length <= 3))
            {
                return $"Локальный диск ({char.ToUpperInvariant(full[0])}:)";
            }

            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return full.TrimEnd('\\');
            }

            return full;
        }

        return GetName(full);
    }

    public static string Combine(string directory, string name)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return name;
        }

        return Path.Combine(directory, name);
    }

    public static string GetRoot(string path)
    {
        var full = SafeFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return full;
        }

        return root.Length == 2 && root[1] == ':' ? root + "\\" : root;
    }

    /// <summary>Сравнение путей без учёта регистра и завершающего разделителя.</summary>
    public static bool PathEquals(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return string.Equals(TrimForCompare(left), TrimForCompare(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True, если path находится строго внутри ancestor.</summary>
    public static bool IsSubPathOf(string path, string ancestor)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(ancestor))
        {
            return false;
        }

        var p = TrimForCompare(path);
        var a = TrimForCompare(ancestor);
        if (string.Equals(p, a, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var prefix = a.EndsWith('\\') ? a : a + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSameOrSubPathOf(string path, string ancestor) =>
        PathEquals(path, ancestor) || IsSubPathOf(path, ancestor);

    /// <summary>Проверяет допустимость имени файла или папки в Windows.</summary>
    public static bool IsValidFileName(string? name, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Имя не может быть пустым.";
            return false;
        }

        if (name is "." or "..")
        {
            error = "Имя не может быть «.» или «..».";
            return false;
        }

        if (name.Length > 255)
        {
            error = "Имя слишком длинное (максимум 255 символов).";
            return false;
        }

        if (name.IndexOfAny(InvalidNameChars) >= 0)
        {
            error = "Имя не может содержать символы \\ / : * ? \" < > |.";
            return false;
        }

        foreach (var ch in name)
        {
            if (ch < 32)
            {
                error = "Имя не может содержать управляющие символы.";
                return false;
            }
        }

        if (name.EndsWith(' ') || name.EndsWith('.'))
        {
            error = "Имя не может заканчиваться точкой или пробелом.";
            return false;
        }

        var stem = name.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(stem))
        {
            error = $"Имя «{name}» зарезервировано Windows.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Подбирает свободное имя в папке: «имя (1).ext», «имя (2).ext», ...
    /// </summary>
    public static string MakeUniqueName(string directory, string desiredName, Func<string, bool> exists, bool isDirectory = false)
    {
        ArgumentNullException.ThrowIfNull(exists);

        if (!exists(Combine(directory, desiredName)))
        {
            return desiredName;
        }

        string stem;
        string extension;
        if (isDirectory)
        {
            stem = desiredName;
            extension = string.Empty;
        }
        else
        {
            var dot = desiredName.LastIndexOf('.');
            if (dot > 0)
            {
                stem = desiredName[..dot];
                extension = desiredName[dot..];
            }
            else
            {
                stem = desiredName;
                extension = string.Empty;
            }
        }

        for (var i = 1; i < 100_000; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            if (!exists(Combine(directory, candidate)))
            {
                return candidate;
            }
        }

        throw new FileSystemException(FileSystemErrorKind.AlreadyExists, desiredName, "Не удалось подобрать свободное имя.");
    }

    /// <summary>Преобразует путь в расширенный путь \\?\ для обхода ограничения MAX_PATH.</summary>
    public static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        var full = SafeFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return @"\\?\" + full;
    }

    /// <summary>Возвращает путь относительно root (для сравнения папок).</summary>
    public static string GetRelativePath(string root, string path)
    {
        var r = TrimForCompare(root);
        var p = SafeFullPath(path).TrimEnd('\\');
        var prefix = r.EndsWith('\\') ? r : r + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? p[prefix.Length..] : p;
    }

    private static string TrimForCompare(string path)
    {
        var trimmed = path.Trim().Trim('"').Replace('/', '\\');
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed + "\\";
        }

        var root = Path.GetPathRoot(trimmed) ?? string.Empty;
        return trimmed.Length > root.Length ? trimmed.TrimEnd('\\') : trimmed;
    }

    private static string SafeFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path ?? string.Empty;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }
}

/// <summary>Русскоязычное форматирование размеров, дат и числительных.</summary>
public static class Formatting
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] SizeUnits = { "КБ", "МБ", "ГБ", "ТБ", "ПБ" };

    public static string FormatSize(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        if (bytes < 1024)
        {
            return $"{bytes} {Plural(bytes, "байт", "байта", "байт")}";
        }

        double value = bytes;
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        }
        while (value >= 1024 && unit < SizeUnits.Length - 1);

        if (value < 9.95)
        {
            return $"{value.ToString("0.#", Ru)} {SizeUnits[unit]}";
        }

        var rounded = Math.Round(value);
        if (rounded >= 1024 && unit < SizeUnits.Length - 1)
        {
            rounded /= 1024;
            unit++;
        }

        return $"{rounded.ToString("N0", Ru)} {SizeUnits[unit]}";
    }

    public static string FormatDate(DateTime value) => value.ToString("dd.MM.yyyy HH:mm", Ru);

    public static string FormatDateShort(DateTime value) => value.ToString("dd.MM.yyyy", Ru);

    /// <summary>Склонение существительных: 1 элемент, 2 элемента, 5 элементов.</summary>
    public static string Plural(long count, string one, string few, string many)
    {
        var n = Math.Abs(count) % 100;
        if (n is >= 11 and <= 14)
        {
            return many;
        }

        return (n % 10) switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }

    public static string FormatCount(long count, string one, string few, string many) =>
        $"{count.ToString("N0", Ru)} {Plural(count, one, few, many)}";

    public static string FormatItems(long count) => FormatCount(count, "элемент", "элемента", "элементов");

    public static string FormatFolders(long count) => FormatCount(count, "папка", "папки", "папок");

    public static string FormatFiles(long count) => FormatCount(count, "файл", "файла", "файлов");

    /// <summary>Тип файла для колонки «Тип» (упрощённый аналог Проводника).</summary>
    public static string GetTypeDisplayName(string extension, bool isDirectory)
    {
        if (isDirectory)
        {
            return "Папка с файлами";
        }

        var ext = extension.TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "" => "Файл",
            "txt" => "Текстовый документ",
            "md" => "Файл Markdown",
            "pdf" => "Документ PDF",
            "doc" or "docx" or "rtf" or "odt" => "Документ Word",
            "xls" or "xlsx" or "csv" or "ods" => "Лист Excel",
            "ppt" or "pptx" or "odp" => "Презентация PowerPoint",
            "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "tif" or "tiff" or "heic" or "ico" => "Изображение",
            "svg" => "Файл SVG",
            "mp4" or "mkv" or "avi" or "mov" or "wmv" or "webm" or "m4v" or "mpg" or "mpeg" => "Видеофайл",
            "mp3" or "wav" or "flac" or "aac" or "ogg" or "wma" or "m4a" or "opus" => "Аудиофайл",
            "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" => "Сжатая папка",
            "iso" => "Образ диска",
            "exe" => "Приложение",
            "msi" => "Пакет установщика Windows",
            "dll" => "Расширение приложения",
            "lnk" => "Ярлык",
            "bat" or "cmd" => "Файл командного сценария",
            "ps1" => "Сценарий PowerShell",
            "cs" => "Файл C#",
            "js" or "ts" or "json" or "xml" or "html" or "htm" or "css" => $"Файл {ext.ToUpperInvariant()}",
            "ini" or "cfg" or "conf" or "log" => $"Файл {ext.ToUpperInvariant()}",
            "ttf" or "otf" or "woff" or "woff2" => "Файл шрифта",
            _ => $"Файл {ext.ToUpperInvariant()}"
        };
    }
}
