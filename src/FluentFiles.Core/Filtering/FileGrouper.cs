using FluentFiles.Core.Models;

namespace FluentFiles.Core.Filtering;

public enum GroupField
{
    None,
    Name,
    Modified,
    Type,
    Size
}

public sealed record FileGroup(string Key, string Title, IReadOnlyList<FileEntry> Items);

/// <summary>Группировка файлов как в Проводнике: по имени, дате изменения, типу и размеру.</summary>
public static class FileGrouper
{
    private const int KB = 1024;
    private const int MB = 1024 * KB;
    private const int GB = 1024 * MB;

    public static IReadOnlyList<FileGroup> Group(IEnumerable<FileEntry> entries, GroupField field, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (field == GroupField.None)
        {
            return Array.Empty<FileGroup>();
        }

        var buckets = new Dictionary<string, (int Rank, string Title, List<FileEntry> Items)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var (key, title, rank) = GetBucket(entry, field, now);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = (rank, title, new List<FileEntry>());
                buckets[key] = bucket;
            }

            bucket.Items.Add(entry);
        }

        return buckets
            .OrderBy(kv => kv.Value.Rank)
            .ThenBy(kv => kv.Value.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(kv => new FileGroup(kv.Key, kv.Value.Title, kv.Value.Items))
            .ToList();
    }

    private static (string Key, string Title, int Rank) GetBucket(FileEntry entry, GroupField field, DateTime now)
    {
        switch (field)
        {
            case GroupField.Name:
            {
                var first = entry.Name.Length > 0 ? char.ToUpperInvariant(entry.Name[0]) : '#';
                if (!char.IsLetter(first))
                {
                    return ("#", "#", 0);
                }

                var title = first.ToString();
                // Латинские буквы идут первыми, затем остальные алфавиты.
                var rank = first <= 'Z' ? 1 + (first - 'A') : 100 + first;
                return (title, title, rank);
            }

            case GroupField.Modified:
            {
                var today = now.Date;
                var date = entry.Modified.Date;
                var days = (today - date).Days;
                if (days <= 0)
                {
                    return ("today", "Сегодня", 0);
                }

                if (days == 1)
                {
                    return ("yesterday", "Вчера", 1);
                }

                if (days <= 7)
                {
                    return ("thisWeek", "На прошлой неделе", 2);
                }

                if (date.Year == today.Year && date.Month == today.Month)
                {
                    return ("thisMonth", "В этом месяце", 3);
                }

                var previousMonth = today.AddMonths(-1);
                if (date.Year == previousMonth.Year && date.Month == previousMonth.Month)
                {
                    return ("lastMonth", "В прошлом месяце", 4);
                }

                if (date.Year == today.Year)
                {
                    return ("thisYear", "В этом году", 5);
                }

                return ("longAgo", "Давно", 6);
            }

            case GroupField.Type:
            {
                var kind = FileFilterEngine.Classify(entry);
                return kind switch
                {
                    FileKindFilter.Folders => ("folders", "Папки", 0),
                    FileKindFilter.Documents => ("documents", "Документы", 1),
                    FileKindFilter.Images => ("images", "Изображения", 2),
                    FileKindFilter.Video => ("video", "Видео", 3),
                    FileKindFilter.Audio => ("audio", "Аудио", 4),
                    FileKindFilter.Archives => ("archives", "Архивы", 5),
                    _ => ("other", "Другие файлы", 6)
                };
            }

            case GroupField.Size:
            {
                if (entry.IsDirectory)
                {
                    return ("folders", "Папки", 0);
                }

                if (entry.Size < 16 * KB)
                {
                    return ("tiny", "Крошечные (до 16 КБ)", 1);
                }

                if (entry.Size < MB)
                {
                    return ("small", "Маленькие (16 КБ – 1 МБ)", 2);
                }

                if (entry.Size < 128 * MB)
                {
                    return ("medium", "Средние (1 – 128 МБ)", 3);
                }

                if (entry.Size < GB)
                {
                    return ("large", "Большие (128 МБ – 1 ГБ)", 4);
                }

                return ("huge", "Огромные (больше 1 ГБ)", 5);
            }

            default:
                return ("all", "Все элементы", 0);
        }
    }
}
