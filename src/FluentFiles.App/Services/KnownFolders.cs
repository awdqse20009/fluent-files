using System.Runtime.InteropServices;
using FluentFiles.App.Interop;
using FluentFiles.Core.Models;

namespace FluentFiles.App.Services;

/// <summary>Пути известных папок Windows (с учётом переноса в OneDrive) через SHGetKnownFolderPath.</summary>
public sealed class KnownFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid DesktopId = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    private static readonly Guid DocumentsId = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    private static readonly Guid PicturesId = new("33E28130-4E1E-4676-835A-98395C3BC3BB");
    private static readonly Guid MusicId = new("4BD8D571-6D19-48D3-BE97-422220080E43");
    private static readonly Guid VideosId = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");
    private static readonly Guid ProfileId = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");

    public KnownFolders()
    {
        DesktopPath = Resolve(DesktopId, Environment.SpecialFolder.DesktopDirectory);
        DownloadsPath = Resolve(DownloadsId, Environment.SpecialFolder.UserProfile, "Downloads");
        DocumentsPath = Resolve(DocumentsId, Environment.SpecialFolder.MyDocuments);
        PicturesPath = Resolve(PicturesId, Environment.SpecialFolder.MyPictures);
        MusicPath = Resolve(MusicId, Environment.SpecialFolder.MyMusic);
        VideosPath = Resolve(VideosId, Environment.SpecialFolder.MyVideos);
        ProfilePath = Resolve(ProfileId, Environment.SpecialFolder.UserProfile);
    }

    public string DesktopPath { get; }

    public string DownloadsPath { get; }

    public string DocumentsPath { get; }

    public string PicturesPath { get; }

    public string MusicPath { get; }

    public string VideosPath { get; }

    public string ProfilePath { get; }

    /// <summary>Быстрые папки для левой панели и представления «Главная»: (глиф, название, путь).</summary>
    public IReadOnlyList<(string Glyph, string Name, string Path)> QuickFolders => new[]
    {
        ("\uE7F4", "Рабочий стол", DesktopPath),
        ("\uE896", "Загрузки", DownloadsPath),
        ("\uE8A5", "Документы", DocumentsPath),
        ("\uEB9F", "Изображения", PicturesPath),
        ("\uE8D6", "Музыка", MusicPath),
        ("\uE714", "Видео", VideosPath)
    };

    public IReadOnlyDictionary<string, Location> CreateShellAliases()
    {
        var aliases = new Dictionary<string, Location>(StringComparer.OrdinalIgnoreCase)
        {
            ["shell:home"] = Location.Home,
            ["shell:gallery"] = Location.Gallery,
            ["shell:thispc"] = Location.ThisPc,
            ["shell:mycomputerfolder"] = Location.ThisPc,
            ["shell:recyclebinfolder"] = Location.RecycleBin,
            ["shell:networkplacesfolder"] = Location.Network,
            ["shell:desktop"] = Location.FromPath(DesktopPath),
            ["shell:downloads"] = Location.FromPath(DownloadsPath),
            ["shell:personal"] = Location.FromPath(DocumentsPath),
            ["shell:documents"] = Location.FromPath(DocumentsPath),
            ["shell:mypictures"] = Location.FromPath(PicturesPath),
            ["shell:pictures"] = Location.FromPath(PicturesPath),
            ["shell:mymusic"] = Location.FromPath(MusicPath),
            ["shell:music"] = Location.FromPath(MusicPath),
            ["shell:myvideo"] = Location.FromPath(VideosPath),
            ["shell:videos"] = Location.FromPath(VideosPath),
            ["shell:profile"] = Location.FromPath(ProfilePath),
            ["shell:userprofiles"] = Location.FromPath(ProfilePath)
        };

        return aliases;
    }

    private static string Resolve(Guid folderId, Environment.SpecialFolder fallback, string? subfolder = null)
    {
        try
        {
            var hr = NativeMethods.SHGetKnownFolderPath(folderId, 0, IntPtr.Zero, out var pointer);
            if (hr == 0 && pointer != IntPtr.Zero)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(pointer);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }
        catch (Exception)
        {
            // Используем запасной вариант через Environment.SpecialFolder.
        }

        var basePath = Environment.GetFolderPath(fallback);
        if (string.IsNullOrWhiteSpace(basePath))
        {
            basePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return string.IsNullOrEmpty(subfolder) ? basePath : Path.Combine(basePath, subfolder);
    }
}
