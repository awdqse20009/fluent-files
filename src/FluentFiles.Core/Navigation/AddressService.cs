using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Navigation;

/// <summary>Разбор текста адресной строки на папку и префикс имени.</summary>
public sealed record AddressInput(string DirectoryPart, string NamePrefix);

public static class AddressParser
{
    public static AddressInput Parse(string? text)
    {
        var value = (text ?? string.Empty).Trim().Trim('"').Replace('/', '\\');
        if (value.Length == 0)
        {
            return new AddressInput(string.Empty, string.Empty);
        }

        if (value.Length == 2 && value[1] == ':')
        {
            return new AddressInput(value + "\\", string.Empty);
        }

        var lastSlash = value.LastIndexOf('\\');
        if (lastSlash < 0)
        {
            return new AddressInput(string.Empty, value);
        }

        var directory = value[..(lastSlash + 1)];
        var prefix = value[(lastSlash + 1)..];

        // "C:\" — корень диска; "\\server\share\" — корень UNC-ресурса.
        if (prefix.Length == 0)
        {
            if (directory.Length == 2 && directory[1] == ':')
            {
                directory += "\\";
            }
        }
        else if (directory.Length == 2 && directory[1] == ':')
        {
            directory += "\\";
        }

        return new AddressInput(directory, prefix);
    }
}

public static class AddressSuggester
{
    /// <summary>
    /// Объединяет подсказки из истории (наиболее свежие сверху) и подпапки указанной папки.
    /// </summary>
    public static IReadOnlyList<string> Suggest(
        string? text,
        IEnumerable<string>? history,
        IEnumerable<FileEntry>? directoryEntries,
        int maxResults = 8)
    {
        var input = (text ?? string.Empty).Trim().Trim('"').Replace('/', '\\');
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? candidate)
        {
            if (result.Count >= maxResults || string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            var normalized = candidate.TrimEnd('\\');
            if (normalized.Length == 0)
            {
                normalized = candidate;
            }

            if (input.Length > 0 && string.Equals(normalized, input.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        if (input.Length == 0)
        {
            foreach (var item in history ?? Array.Empty<string>())
            {
                Add(item);
            }

            return result;
        }

        foreach (var item in history ?? Array.Empty<string>())
        {
            if (item.StartsWith(input, StringComparison.OrdinalIgnoreCase))
            {
                Add(item);
            }
        }

        var parsed = AddressParser.Parse(input);
        if (directoryEntries != null && parsed.DirectoryPart.Length > 0)
        {
            var prefix = parsed.NamePrefix;
            foreach (var entry in directoryEntries
                         .Where(e => e.IsDirectory && e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(e => e.Name, NaturalNameComparer.Instance)
                         .Take(maxResults * 2))
            {
                Add(PathUtil.Combine(parsed.DirectoryPart, entry.Name));
            }
        }

        return result;
    }

    private sealed class NaturalNameComparer : IComparer<string>
    {
        public static readonly NaturalNameComparer Instance = new();

        public int Compare(string? x, string? y) =>
            string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
    }
}

/// <summary>Преобразует введённый пользователем текст (путь, shell:-ссылку, переменные) в Location.</summary>
public sealed class ShellLocationResolver
{
    private readonly IReadOnlyDictionary<string, Location> _shellAliases;
    private readonly Func<string, string?> _expandEnvironment;

    public ShellLocationResolver(
        IReadOnlyDictionary<string, Location> shellAliases,
        Func<string, string?>? expandEnvironment = null)
    {
        _shellAliases = shellAliases ?? throw new ArgumentNullException(nameof(shellAliases));
        _expandEnvironment = expandEnvironment ?? Environment.ExpandEnvironmentVariables;
    }

    public bool TryResolve(string? input, out Location location, out string? error)
    {
        location = Location.Home;
        error = null;

        var text = (input ?? string.Empty).Trim().Trim('"');
        if (text.Length == 0)
        {
            error = "Введите путь к папке.";
            return false;
        }

        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            var key = text.ToLowerInvariant();
            if (_shellAliases.TryGetValue(key, out var alias))
            {
                location = alias;
                return true;
            }

            error = $"Расположение «{text}» не поддерживается.";
            return false;
        }

        var expanded = _expandEnvironment(text) ?? text;
        if (expanded.IndexOf('%') >= 0)
        {
            error = "Не удалось раскрыть переменную окружения в пути.";
            return false;
        }

        if (!PathUtil.TryNormalize(expanded, out var normalized))
        {
            error = "Недопустимый путь.";
            return false;
        }

        location = Location.FromPath(normalized);
        return true;
    }
}
