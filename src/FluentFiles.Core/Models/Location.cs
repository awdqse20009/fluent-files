using FluentFiles.Core.FileSystem;

namespace FluentFiles.Core.Models;

public enum LocationKind
{
    FileSystem,
    Home,
    Gallery,
    ThisPc,
    RecycleBin,
    Network
}

/// <summary>
/// Пункт навигации. Либо реальный путь файловой системы, либо виртуальное представление
/// (Главная, Галерея, Этот компьютер, Корзина, Сеть).
/// </summary>
public sealed record Location(LocationKind Kind, string Path = "")
{
    public static readonly Location Home = new(LocationKind.Home);
    public static readonly Location Gallery = new(LocationKind.Gallery);
    public static readonly Location ThisPc = new(LocationKind.ThisPc);
    public static readonly Location RecycleBin = new(LocationKind.RecycleBin);
    public static readonly Location Network = new(LocationKind.Network);

    public static Location FromPath(string path) => new(LocationKind.FileSystem, path);

    public bool IsFileSystem => Kind == LocationKind.FileSystem;

    public string DisplayName => Kind switch
    {
        LocationKind.Home => "Главная",
        LocationKind.Gallery => "Галерея",
        LocationKind.ThisPc => "Этот компьютер",
        LocationKind.RecycleBin => "Корзина",
        LocationKind.Network => "Сеть",
        _ => PathUtil.GetDisplayName(Path)
    };

    public string Serialize() => Kind == LocationKind.FileSystem ? Path : "shell:" + Kind;

    public static Location Deserialize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Home;
        }

        if (value.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return Enum.TryParse<LocationKind>(value["shell:".Length..], ignoreCase: true, out var kind)
                ? new Location(kind)
                : Home;
        }

        return FromPath(value);
    }

    public override string ToString() => DisplayName;
}
