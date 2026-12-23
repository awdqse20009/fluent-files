using System.Globalization;
using System.Text;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Operations;

public sealed record BulkRenameOptions(string Template, int StartNumber = 1, int Step = 1, bool PreserveExtension = true);

public sealed record BulkRenameItem(string SourcePath, string OriginalName, string NewName, string? Error)
{
    public bool IsValid => Error is null;

    public bool HasChange => Error is null && !string.Equals(OriginalName, NewName, StringComparison.Ordinal);
}

public sealed record BulkRenamePlan(IReadOnlyList<BulkRenameItem> Items)
{
    public bool HasErrors => Items.Any(i => i.Error != null);

    public bool HasChanges => Items.Any(i => i.HasChange);

    public IReadOnlyList<BulkRenameItem> ValidItems => Items.Where(i => i.IsValid).ToList();
}

/// <summary>
/// Пакетное переименование по шаблону.
/// Поддерживаются токены: {name} — имя без расширения, {ext} — расширение без точки,
/// {n}/{nn}/{nnn}... — счётчик с ведущими нулями, {date} или {date:ФОРМАТ}, {parent} — имя родительской папки.
/// Литеральные фигурные скобки: {{ и }}.
/// </summary>
public static class BulkRenamePlanner
{
    public static BulkRenamePlan CreatePlan(
        IEnumerable<FileEntry> entries,
        BulkRenameOptions options,
        Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(options);

        var list = entries.ToList();
        var sourcePaths = new HashSet<string>(list.Select(e => e.FullPath), StringComparer.OrdinalIgnoreCase);
        var template = options.Template ?? string.Empty;
        var templateHasExtensionToken = ContainsExtensionToken(template);

        var results = new List<(FileEntry Entry, string NewName, string? Error)>();

        for (var i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            var number = options.StartNumber + i * options.Step;
            var isDirectory = entry.IsDirectory;
            var extension = isDirectory ? string.Empty : entry.Extension;
            var stem = isDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
            if (string.IsNullOrEmpty(stem))
            {
                stem = entry.Name;
            }

            string formatted;
            try
            {
                formatted = FormatTemplate(template, entry, stem, extension.TrimStart('.'), number);
            }
            catch (FormatException ex)
            {
                results.Add((entry, entry.Name, ex.Message));
                continue;
            }

            var newName = formatted.Trim();

            if (!isDirectory && options.PreserveExtension && !templateHasExtensionToken && extension.Length > 0
                && !newName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                newName += extension;
            }

            if (!PathUtil.IsValidFileName(newName, out var validationError))
            {
                results.Add((entry, entry.Name, validationError ?? "Недопустимое имя."));
                continue;
            }

            var parent = PathUtil.GetParent(entry.FullPath) ?? PathUtil.GetRoot(entry.FullPath);
            var targetPath = PathUtil.Combine(parent, newName);
            var isCaseOnlyChange = PathUtil.PathEquals(targetPath, entry.FullPath);

            if (exists != null && !isCaseOnlyChange && exists(targetPath) && !sourcePaths.Contains(targetPath))
            {
                results.Add((entry, newName, $"Элемент «{newName}» уже существует."));
                continue;
            }

            results.Add((entry, newName, null));
        }

        // Дубликаты имён внутри пакета.
        var duplicateGroups = results
            .Select((item, index) => (item, index))
            .Where(x => x.item.Error == null)
            .GroupBy(x => x.item.NewName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var group in duplicateGroups)
        {
            foreach (var (item, index) in group)
            {
                results[index] = (item.Entry, item.NewName, $"Имя «{item.NewName}» повторяется в пакете.");
            }
        }

        var items = results
            .Select(r => new BulkRenameItem(r.Entry.FullPath, r.Entry.Name, r.NewName, r.Error))
            .ToList();

        return new BulkRenamePlan(items);
    }

    /// <summary>Подставляет значения в шаблон для одного элемента.</summary>
    public static string FormatTemplate(string template, FileEntry entry, string stem, string extensionWithoutDot, int number)
    {
        var result = new StringBuilder(template.Length + 32);
        var i = 0;

        while (i < template.Length)
        {
            var ch = template[i];
            if (ch == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    result.Append('{');
                    i += 2;
                    continue;
                }

                var close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    throw new FormatException("Незакрытая фигурная скобка в шаблоне.");
                }

                var token = template[(i + 1)..close].Trim();
                if (token.Length == 0)
                {
                    throw new FormatException("Пустой токен «{}» в шаблоне.");
                }

                result.Append(EvaluateToken(token, entry, stem, extensionWithoutDot, number));
                i = close + 1;
                continue;
            }

            if (ch == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}')
                {
                    result.Append('}');
                    i += 2;
                    continue;
                }

                throw new FormatException("Лишняя закрывающая фигурная скобка в шаблоне. Для литерала используйте }}.");
            }

            result.Append(ch);
            i++;
        }

        return result.ToString();
    }

    private static string EvaluateToken(string token, FileEntry entry, string stem, string extensionWithoutDot, int number)
    {
        var lower = token.ToLowerInvariant();

        if (lower == "name")
        {
            return stem;
        }

        if (lower == "ext")
        {
            return extensionWithoutDot;
        }

        if (lower == "parent")
        {
            var parent = PathUtil.GetParent(entry.FullPath);
            return parent == null ? string.Empty : PathUtil.GetName(parent);
        }

        if (lower == "date")
        {
            return entry.Modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (lower.StartsWith("date:", StringComparison.Ordinal))
        {
            var format = token[5..].Trim();
            if (format.Length == 0)
            {
                throw new FormatException("Не указан формат даты в токене {date:...}.");
            }

            try
            {
                return entry.Modified.ToString(format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                throw new FormatException($"Недопустимый формат даты «{format}».");
            }
        }

        if (lower.Length >= 1 && lower.All(c => c == 'n'))
        {
            if (number < 0)
            {
                throw new FormatException("Счётчик не может быть отрицательным.");
            }

            return number.ToString("D" + lower.Length, CultureInfo.InvariantCulture);
        }

        throw new FormatException($"Неизвестный токен «{{{token}}}».");
    }

    private static bool ContainsExtensionToken(string template)
    {
        var i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                var close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    return false;
                }

                var token = template[(i + 1)..close].Trim();
                if (string.Equals(token, "ext", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                i = close + 1;
                continue;
            }

            i++;
        }

        return false;
    }
}
