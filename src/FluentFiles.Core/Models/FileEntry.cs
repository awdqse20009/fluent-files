namespace FluentFiles.Core.Models;

/// <summary>Платформонезависимая копия флагов атрибутов файла.</summary>
[Flags]
public enum FileAttributesFlags
{
    None = 0,
    ReadOnly = 1,
    Hidden = 2,
    System = 4,
    Directory = 16,
    Archive = 32,
    Temporary = 256,
    SparseFile = 512,
    ReparsePoint = 1024,
    Compressed = 2048,
    Offline = 4096,
    Encrypted = 16384,
    Other = 32768
}

/// <summary>Запись файла или папки, полученная от слоя файловой системы.</summary>
public sealed record FileEntry
{
    public required string FullPath { get; init; }
    public required string Name { get; init; }
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public FileAttributesFlags Attributes { get; init; }

    /// <summary>Расширение вместе с точкой (".txt"); у папок и файлов без расширения — пустая строка.</summary>
    public string Extension => IsDirectory ? string.Empty : GetExtension(Name);

    /// <summary>Скрытые и системные элементы скрываются Проводником по умолчанию.</summary>
    public bool IsHidden => (Attributes & (FileAttributesFlags.Hidden | FileAttributesFlags.System)) != 0;

    public bool IsSystem => (Attributes & FileAttributesFlags.System) != 0;

    public bool IsReadOnly => (Attributes & FileAttributesFlags.ReadOnly) != 0;

    public static string GetExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[dot..] : string.Empty;
    }
}
