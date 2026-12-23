namespace FluentFiles.Core.Models;

public enum DriveKind
{
    Unknown,
    NoRootDirectory,
    Removable,
    Fixed,
    Network,
    CdRom,
    Ram
}

/// <summary>Логический диск для представления «Этот компьютер».</summary>
public sealed record DriveEntry(
    string RootPath,
    string Label,
    string Format,
    DriveKind Kind,
    long TotalSize,
    long FreeSpace,
    bool IsReady)
{
    public string DriveLetter => RootPath.TrimEnd('\\');

    public string KindDisplayName => Kind switch
    {
        DriveKind.Fixed => "Локальный диск",
        DriveKind.Removable => "Съемный диск",
        DriveKind.Network => "Сетевой диск",
        DriveKind.CdRom => "Дисковод компакт-дисков",
        DriveKind.Ram => "Диск в оперативной памяти",
        _ => "Диск"
    };

    public string DisplayName => string.IsNullOrWhiteSpace(Label)
        ? $"{KindDisplayName} ({DriveLetter})"
        : $"{Label} ({DriveLetter})";
}
