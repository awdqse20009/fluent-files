using FluentFiles.Core.Models;

namespace FluentFiles.Core.Filtering;

public enum FileKindFilter
{
    All,
    Folders,
    Files,
    Documents,
    Images,
    Video,
    Audio,
    Archives,
    Other
}

/// <summary>Фильтр списка файлов: поиск по имени, тип, дата изменения, размер, скрытые элементы.</summary>
public sealed record FileFilter
{
    public string SearchText { get; init; } = string.Empty;

    public FileKindFilter Kind { get; init; } = FileKindFilter.All;

    public DateTime? ModifiedAfter { get; init; }

    public DateTime? ModifiedBefore { get; init; }

    public long? MinSize { get; init; }

    public long? MaxSize { get; init; }

    public bool ShowHidden { get; init; }

    /// <summary>Есть ли активные условия (кроме показа скрытых).</summary>
    public bool IsActive =>
        !string.IsNullOrWhiteSpace(SearchText)
        || Kind != FileKindFilter.All
        || ModifiedAfter.HasValue
        || ModifiedBefore.HasValue
        || MinSize.HasValue
        || MaxSize.HasValue;

    public bool HasTypeDateOrSizeFilter =>
        Kind != FileKindFilter.All
        || ModifiedAfter.HasValue
        || ModifiedBefore.HasValue
        || MinSize.HasValue
        || MaxSize.HasValue;
}

public static class FileFilterEngine
{
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "doc", "docx", "rtf", "odt", "pdf", "xls", "xlsx", "ods", "ppt", "pptx", "odp", "csv", "md", "one", "epub"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff", "heic", "heif", "ico", "svg", "jfif", "raw", "psd"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "mpg", "mpeg", "flv", "3gp", "ts", "mts", "m2ts"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "wav", "flac", "aac", "ogg", "wma", "m4a", "opus", "aiff", "mid", "midi"
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso", "cab", "tgz", "zst"
    };

    public static bool Matches(FileEntry entry, FileFilter filter)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(filter);

        if (entry.IsHidden && !filter.ShowHidden)
        {
            return false;
        }

        switch (filter.Kind)
        {
            case FileKindFilter.Folders when !entry.IsDirectory:
            case FileKindFilter.Files or FileKindFilter.Documents or FileKindFilter.Images or FileKindFilter.Video
                or FileKindFilter.Audio or FileKindFilter.Archives or FileKindFilter.Other when entry.IsDirectory:
                return false;
        }

        if (!entry.IsDirectory && filter.Kind is not (FileKindFilter.All or FileKindFilter.Files or FileKindFilter.Folders))
        {
            if (Classify(entry) != filter.Kind)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            var terms = filter.SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var term in terms)
            {
                if (entry.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return false;
                }
            }
        }

        if (filter.ModifiedAfter is { } after && entry.Modified < after)
        {
            return false;
        }

        if (filter.ModifiedBefore is { } before && entry.Modified > before)
        {
            return false;
        }

        if (!entry.IsDirectory)
        {
            if (filter.MinSize is { } min && entry.Size < min)
            {
                return false;
            }

            if (filter.MaxSize is { } max && entry.Size > max)
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<FileEntry> Apply(IEnumerable<FileEntry> entries, FileFilter filter)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(filter);
        return entries.Where(e => Matches(e, filter)).ToList();
    }

    /// <summary>Категория файла по расширению. Для папок возвращается Folders.</summary>
    public static FileKindFilter Classify(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            return FileKindFilter.Folders;
        }

        var ext = entry.Extension.TrimStart('.');
        if (ext.Length == 0)
        {
            return FileKindFilter.Other;
        }

        if (DocumentExtensions.Contains(ext))
        {
            return FileKindFilter.Documents;
        }

        if (ImageExtensions.Contains(ext))
        {
            return FileKindFilter.Images;
        }

        if (VideoExtensions.Contains(ext))
        {
            return FileKindFilter.Video;
        }

        if (AudioExtensions.Contains(ext))
        {
            return FileKindFilter.Audio;
        }

        if (ArchiveExtensions.Contains(ext))
        {
            return FileKindFilter.Archives;
        }

        return FileKindFilter.Other;
    }

    public static bool IsImage(string extension) => ImageExtensions.Contains(extension.TrimStart('.'));
}
