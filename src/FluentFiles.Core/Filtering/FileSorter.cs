using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Filtering;

public enum SortField
{
    Name,
    Modified,
    Type,
    Size
}

public sealed record SortDescription(SortField Field = SortField.Name, bool Descending = false, bool FoldersFirst = true);

/// <summary>Натуральное сравнение имён: «file2» идёт раньше «file10».</summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var i = 0;
        var j = 0;
        while (i < x.Length && j < y.Length)
        {
            var cx = x[i];
            var cy = y[j];

            if (char.IsDigit(cx) && char.IsDigit(cy))
            {
                var startX = i;
                while (i < x.Length && x[i] == '0')
                {
                    i++;
                }

                var digitsStartX = i;
                while (i < x.Length && char.IsDigit(x[i]))
                {
                    i++;
                }

                var startY = j;
                while (j < y.Length && y[j] == '0')
                {
                    j++;
                }

                var digitsStartY = j;
                while (j < y.Length && char.IsDigit(y[j]))
                {
                    j++;
                }

                var lengthX = i - digitsStartX;
                var lengthY = j - digitsStartY;
                if (lengthX != lengthY)
                {
                    return lengthX.CompareTo(lengthY);
                }

                for (var k = 0; k < lengthX; k++)
                {
                    var diff = x[digitsStartX + k].CompareTo(y[digitsStartY + k]);
                    if (diff != 0)
                    {
                        return diff;
                    }
                }

                var zerosX = digitsStartX - startX;
                var zerosY = digitsStartY - startY;
                if (zerosX != zerosY)
                {
                    return zerosX.CompareTo(zerosY);
                }

                continue;
            }

            var upperX = char.ToUpperInvariant(cx);
            var upperY = char.ToUpperInvariant(cy);
            if (upperX != upperY)
            {
                return upperX.CompareTo(upperY);
            }

            i++;
            j++;
        }

        var remaining = (x.Length - i).CompareTo(y.Length - j);
        if (remaining != 0)
        {
            return remaining;
        }

        return string.CompareOrdinal(x, y);
    }
}

public static class FileSorter
{
    public static IReadOnlyList<FileEntry> Sort(IEnumerable<FileEntry> entries, SortDescription description)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(description);

        var comparer = new FieldComparer(description.Field, description.Descending);
        IOrderedEnumerable<FileEntry> ordered = description.FoldersFirst
            ? entries.OrderByDescending(e => e.IsDirectory)
            : entries.OrderBy(_ => 0);

        return ordered.ThenBy(e => e, comparer).ToList();
    }

    private sealed class FieldComparer : IComparer<FileEntry>
    {
        private readonly SortField _field;
        private readonly bool _descending;

        public FieldComparer(SortField field, bool descending)
        {
            _field = field;
            _descending = descending;
        }

        public int Compare(FileEntry? x, FileEntry? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            var result = _field switch
            {
                SortField.Modified => x.Modified.CompareTo(y.Modified),
                SortField.Size => x.Size.CompareTo(y.Size),
                SortField.Type => string.Compare(
                    Formatting.GetTypeDisplayName(x.Extension, x.IsDirectory),
                    Formatting.GetTypeDisplayName(y.Extension, y.IsDirectory),
                    StringComparison.CurrentCultureIgnoreCase),
                _ => NaturalStringComparer.Instance.Compare(x.Name, y.Name)
            };

            if (result != 0)
            {
                return _descending ? -result : result;
            }

            return NaturalStringComparer.Instance.Compare(x.Name, y.Name);
        }
    }
}
