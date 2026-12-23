using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using FluentFiles.Core.Navigation;
using FluentFiles.Core.Operations;
using FluentFiles.Core.Services;
using FluentFiles.Core.Abstractions;

namespace FluentFiles.App.Services;

/// <summary>Корень композиции сервисов приложения. Создаётся через DI в App.xaml.cs.</summary>
public sealed class AppServices
{
    public AppServices(
        IFileSystem fileSystem,
        IOperationQueue operationQueue,
        IAppLogger logger,
        SettingsStore settingsStore,
        SessionStore sessionStore,
        ShellIconService icons,
        IClipboardService clipboard,
        IRecycleBinService recycleBin,
        IShellLauncher launcher,
        ShellLocationResolver locationResolver,
        KnownFolders knownFolders,
        UiDispatcher ui,
        DialogService dialogs,
        DialogConflictResolver conflictResolver)
    {
        FileSystem = fileSystem;
        OperationQueue = operationQueue;
        Logger = logger;
        SettingsStore = settingsStore;
        SessionStore = sessionStore;
        Icons = icons;
        Clipboard = clipboard;
        RecycleBin = recycleBin;
        Launcher = launcher;
        LocationResolver = locationResolver;
        KnownFolders = knownFolders;
        Ui = ui;
        Dialogs = dialogs;
        ConflictResolver = conflictResolver;
        Settings = settingsStore.Load();
    }

    public IFileSystem FileSystem { get; }

    public IOperationQueue OperationQueue { get; }

    public IAppLogger Logger { get; }

    public SettingsStore SettingsStore { get; }

    public SessionStore SessionStore { get; }

    public ShellIconService Icons { get; }

    public IClipboardService Clipboard { get; }

    public IRecycleBinService RecycleBin { get; }

    public IShellLauncher Launcher { get; }

    public ShellLocationResolver LocationResolver { get; }

    public KnownFolders KnownFolders { get; }

    public UiDispatcher Ui { get; }

    public DialogService Dialogs { get; }

    public DialogConflictResolver ConflictResolver { get; }

    /// <summary>Текущие настройки. Меняются только через UpdateSettings/мутаторы ниже.</summary>
    public AppSettings Settings { get; private set; }

    public event Action? SettingsChanged;

    public event Action? PinnedFoldersChanged;

    public void UpdateSettings(AppSettings settings)
    {
        SettingsStore.Normalize(settings);
        Settings = settings;
        SettingsStore.Save(Settings);
        SettingsChanged?.Invoke();
    }

    public void SaveSettings() => SettingsStore.Save(Settings);

    public void AddRecentLocation(Location location)
    {
        var key = location.Serialize();
        Settings.RecentLocations.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
        Settings.RecentLocations.Insert(0, key);
        if (Settings.RecentLocations.Count > 50)
        {
            Settings.RecentLocations.RemoveRange(50, Settings.RecentLocations.Count - 50);
        }

        SettingsStore.Save(Settings);
    }

    public bool IsPinned(string path) => Settings.PinnedFolders.Any(p => PathUtil.PathEquals(p, path));

    public void PinFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsPinned(path))
        {
            return;
        }

        Settings.PinnedFolders.Add(path);
        SettingsStore.Save(Settings);
        PinnedFoldersChanged?.Invoke();
    }

    public void UnpinFolder(string path)
    {
        if (Settings.PinnedFolders.RemoveAll(p => PathUtil.PathEquals(p, path)) > 0)
        {
            SettingsStore.Save(Settings);
            PinnedFoldersChanged?.Invoke();
        }
    }

    public void TogglePinnedFolder(string path)
    {
        if (IsPinned(path))
        {
            UnpinFolder(path);
        }
        else
        {
            PinFolder(path);
        }
    }
}
