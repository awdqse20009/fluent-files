using FluentFiles.App.Services;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Navigation;
using FluentFiles.Core.Operations;
using FluentFiles.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FluentFiles.App;

public partial class App : Application
{
    private ServiceProvider? _provider;
    private FileLogger? _logger;

    public App()
    {
        InitializeComponent();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _logger?.Error("Необработанное исключение в домене приложения.", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _logger?.Error("Необработанное исключение фоновой задачи.", args.Exception);
            args.SetObserved();
        };
    }

    public static new App Current => (App)Application.Current;

    public AppServices Services { get; private set; } = null!;

    public static List<MainWindow> ActiveWindows { get; } = new();

    public static MainWindow? ActiveWindow { get; private set; }

    public static IntPtr ActiveWindowHandle { get; set; }

    public static void RegisterWindow(MainWindow window)
    {
        ActiveWindows.Add(window);
        SetActiveWindow(window);
    }

    public static void UnregisterWindow(MainWindow window)
    {
        ActiveWindows.Remove(window);
        if (ReferenceEquals(ActiveWindow, window))
        {
            ActiveWindow = ActiveWindows.LastOrDefault();
        }

        if (ActiveWindow != null)
        {
            ActiveWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(ActiveWindow);
        }
    }

    public static void SetActiveWindow(MainWindow window)
    {
        ActiveWindow = window;
        ActiveWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentFiles");
        var logger = new FileLogger(Path.Combine(dataDirectory, "logs"));
        _logger = logger;
        logger.Info($"Запуск Fluent Files. Аргументы: {string.Join(" ", Environment.GetCommandLineArgs().Skip(1))}");

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var services = new ServiceCollection();

        services.AddSingleton<IAppLogger>(logger);
        services.AddSingleton<IFileSystem, Win32FileSystem>();
        services.AddSingleton(new SettingsStore(Path.Combine(dataDirectory, "settings.json"), logger));
        services.AddSingleton(new SessionStore(Path.Combine(dataDirectory, "session.json"), logger));
        services.AddSingleton(new UiDispatcher(dispatcher));
        services.AddSingleton<IDispatcher>(sp => sp.GetRequiredService<UiDispatcher>());
        services.AddSingleton<DialogService>();
        services.AddSingleton<DialogConflictResolver>();
        services.AddSingleton<IConflictResolver>(sp => sp.GetRequiredService<DialogConflictResolver>());
        services.AddSingleton<IOperationQueue>(sp => new OperationQueue(
            sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<IConflictResolver>(),
            sp.GetRequiredService<IAppLogger>(),
            sp.GetRequiredService<IDispatcher>()));
        services.AddSingleton<ShellIconService>();
        services.AddSingleton<IClipboardService, Win32ClipboardService>();
        services.AddSingleton<IRecycleBinService, RecycleBinService>();
        services.AddSingleton<IShellLauncher, ShellLauncher>();
        services.AddSingleton<KnownFolders>();
        services.AddSingleton(sp => new ShellLocationResolver(sp.GetRequiredService<KnownFolders>().CreateShellAliases()));
        services.AddSingleton<AppServices>();

        _provider = services.BuildServiceProvider();
        Services = _provider.GetRequiredService<AppServices>();
        Services.Dialogs.RootProvider = () => ActiveWindow?.Content?.XamlRoot;

        var session = Services.SessionStore.Load();
        var startupPath = GetStartupPath();
        var window = new MainWindow(Services, session, startupPath);
        window.Activate();
    }

    /// <summary>Первый аргумент командной строки, являющийся существующей папкой или файлом.</summary>
    private static string? GetStartupPath()
    {
        foreach (var raw in Environment.GetCommandLineArgs().Skip(1))
        {
            var argument = raw.Trim().Trim('"');
            if (argument.Length == 0 || argument.StartsWith('-') || argument.StartsWith('/'))
            {
                continue;
            }

            try
            {
                var full = Path.GetFullPath(argument);
                if (Directory.Exists(full) || File.Exists(full))
                {
                    return full;
                }
            }
            catch (Exception)
            {
                // Аргумент не является путём — пропускаем.
            }
        }

        return null;
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        _logger?.Error("Необработанное исключение UI-потока.", e.Exception);
    }
}
