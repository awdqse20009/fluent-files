using FluentFiles.App.Interop;
using FluentFiles.App.Services;
using FluentFiles.App.Views;
using FluentFiles.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace FluentFiles.App;

/// <summary>
/// Окно приложения: Mica-фон, вкладки в заголовке (custom title bar), размеры/позиция и сохранение сессии.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly MainPage _page;
    private bool _closed;

    public MainWindow(AppServices services, SessionState session, string? startupPath, bool emptyForTearOut = false)
    {
        _services = services;
        InitializeComponent();

        _page = new MainPage(services, session, startupPath, emptyForTearOut) { OwnerWindow = this };
        RootHost.Children.Add(_page);

        Title = "Fluent Files";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(_page.TitleBarDragRegion);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentFiles.ico");
        if (File.Exists(iconPath))
        {
            try
            {
                AppWindow.SetIcon(iconPath);
            }
            catch (Exception ex)
            {
                services.Logger.Warn("Не удалось установить значок окна.", ex);
            }
        }

        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
            }
        }
        catch (Exception ex)
        {
            services.Logger.Warn("Mica недоступен, используется обычный фон.", ex);
        }

        ApplyTheme();
        ApplyWindowPlacement(session);

        _services.SettingsChanged += OnSettingsChanged;
        RootHost.ActualThemeChanged += (_, _) => UpdateCaptionColors();
        Activated += OnActivated;
        Closed += OnClosed;

        App.RegisterWindow(this);
    }

    public MainPage Page => _page;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        App.SetActiveWindow(this);
    }

    private void OnSettingsChanged() => ApplyTheme();

    private void ApplyTheme()
    {
        RootHost.RequestedTheme = _services.Settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        UpdateCaptionColors();
    }

    private void UpdateCaptionColors()
    {
        var titleBar = AppWindow.TitleBar;
        var dark = RootHost.ActualTheme == ElementTheme.Dark;

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(110, 0, 0, 0);
        titleBar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
        titleBar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(45, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
    }

    private void ApplyWindowPlacement(SessionState session)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = NativeMethods.GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;

        var isFreshDefault = session.WindowX < 0 && session.WindowWidth == 1280 && session.WindowHeight == 820;
        var width = isFreshDefault ? (int)(1280 * scale) : session.WindowWidth;
        var height = isFreshDefault ? (int)(820 * scale) : session.WindowHeight;
        width = Math.Clamp(width, 640, work.Width);
        height = Math.Clamp(height, 420, work.Height);

        int x;
        int y;
        var hasSavedPosition = !isFreshDefault
                              && session.WindowX >= work.X - 50
                              && session.WindowY >= work.Y - 50
                              && session.WindowX < work.X + work.Width - 100
                              && session.WindowY < work.Y + work.Height - 100;

        if (hasSavedPosition)
        {
            x = Math.Clamp(session.WindowX, work.X, work.X + work.Width - 200);
            y = Math.Clamp(session.WindowY, work.Y, work.Y + work.Height - 150);
        }
        else
        {
            x = work.X + (work.Width - width) / 2;
            y = work.Y + (work.Height - height) / 2;
        }

        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

        if (session.IsMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _services.SettingsChanged -= OnSettingsChanged;

        try
        {
            if (_services.Settings.RestoreTabs)
            {
                var session = _page.CaptureSession();
                if (session.Tabs.Count > 0)
                {
                    _services.SessionStore.Save(session);
                }
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось сохранить состояние сессии.", ex);
        }

        _page.Dispose();
        App.UnregisterWindow(this);

        // Закрытие последнего окна завершает приложение (в том числе для unpackaged-запуска).
        if (App.ActiveWindows.Count == 0)
        {
            Application.Current.Exit();
        }
    }
}
