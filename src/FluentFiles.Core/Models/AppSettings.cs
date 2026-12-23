using FluentFiles.Core.Filtering;
using FluentFiles.Core.Operations;
using FluentFiles.Core.Services;

namespace FluentFiles.Core.Models;

/// <summary>Пользовательские настройки приложения (хранятся в settings.json).</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "System";

    public bool ShowHidden { get; set; }

    public bool ShowExtensions { get; set; }

    public string ViewMode { get; set; } = "Details";

    public string SortField { get; set; } = "Name";

    public bool SortDescending { get; set; }

    public string GroupField { get; set; } = "None";

    public bool DualPane { get; set; }

    public bool PreviewPane { get; set; }

    public bool RestoreTabs { get; set; } = true;

    public bool ConfirmPermanentDelete { get; set; } = true;

    public List<string> PinnedFolders { get; set; } = new();

    /// <summary>Недавние расположения (пути и shell:-ссылки), самые свежие — первыми.</summary>
    public List<string> RecentLocations { get; set; } = new();

    public Dictionary<string, string> Hotkeys { get; set; } = HotkeyMap.CreateDefaults();

    public AppSettings Clone()
    {
        return new AppSettings
        {
            Theme = Theme,
            ShowHidden = ShowHidden,
            ShowExtensions = ShowExtensions,
            ViewMode = ViewMode,
            SortField = SortField,
            SortDescending = SortDescending,
            GroupField = GroupField,
            DualPane = DualPane,
            PreviewPane = PreviewPane,
            RestoreTabs = RestoreTabs,
            ConfirmPermanentDelete = ConfirmPermanentDelete,
            PinnedFolders = new List<string>(PinnedFolders),
            RecentLocations = new List<string>(RecentLocations),
            Hotkeys = new Dictionary<string, string>(Hotkeys)
        };
    }

    public SortDescription ToSortDescription() => new(
        Enum.TryParse<FluentFiles.Core.Filtering.SortField>(SortField, ignoreCase: true, out var field)
            ? field
            : FluentFiles.Core.Filtering.SortField.Name,
        SortDescending);

    public GroupField ToGroupField() => Enum.TryParse<FluentFiles.Core.Filtering.GroupField>(GroupField, ignoreCase: true, out var field)
        ? field
        : FluentFiles.Core.Filtering.GroupField.None;

    public FileFilter BuildFilter(bool showHidden) => new()
    {
        ShowHidden = showHidden
    };

    public BulkRenameOptions DefaultBulkRenameOptions => new("{name} ({n})");
}

public sealed class SessionTab
{
    public string Left { get; set; } = "shell:Home";

    public string Right { get; set; } = "shell:Home";

    public bool DualPane { get; set; }

    public int ActivePane { get; set; }
}

/// <summary>Состояние окна и вкладок для восстановления при запуске.</summary>
public sealed class SessionState
{
    public List<SessionTab> Tabs { get; set; } = new();

    public int ActiveTabIndex { get; set; }

    public int WindowX { get; set; } = -1;

    public int WindowY { get; set; } = -1;

    public int WindowWidth { get; set; } = 1280;

    public int WindowHeight { get; set; } = 820;

    public bool IsMaximized { get; set; }
}
