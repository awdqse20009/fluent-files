using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using FluentFiles.Core.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FluentFiles.App.Views;

/// <summary>
/// Страница окна: владеет TabView, вкладками, горячими клавишами и восстановлением сессии.
/// </summary>
public sealed partial class MainPage : UserControl, ITabPageHost
{
    private sealed class TabEntry
    {
        public required TabViewModel Tab { get; init; }
        public required TabPage Page { get; init; }
        public required TabViewItem Item { get; init; }
    }

    private sealed record ClosedTab(Location Left, Location Right, bool DualPane, int ActivePane);

    private readonly AppServices _services;
    private readonly SessionState? _session;
    private readonly string? _startupPath;
    private readonly bool _emptyForTearOut;
    private readonly List<TabEntry> _entries = new();
    private readonly List<ClosedTab> _closedTabs = new();
    private readonly Dictionary<(VirtualKey Key, VirtualKeyModifiers Modifiers), string> _acceleratorCommands = new();
    private bool _initialized;
    private MainPage? _tearOutPage;

    public MainPage(AppServices services, SessionState? session, string? startupPath, bool emptyForTearOut = false)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _session = session;
        _startupPath = startupPath;
        _emptyForTearOut = emptyForTearOut;
        InitializeComponent();
        Loaded += OnLoaded;
        _services.SettingsChanged += OnSettingsChanged;
    }

    public MainWindow? OwnerWindow { get; set; }

    public Grid TitleBarDragRegion => DragRegion;

    public TabViewModel? SelectedTab => (Tabs.SelectedItem as TabViewItem)?.Header as TabViewModel;

    public TabPage? SelectedPage => _entries.FirstOrDefault(e => ReferenceEquals(e.Item, Tabs.SelectedItem))?.Page;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        BuildAccelerators();

        if (_emptyForTearOut)
        {
            return;
        }

        if (_startupPath == null && _services.Settings.RestoreTabs && _session is { Tabs.Count: > 0 })
        {
            foreach (var tab in _session.Tabs.Take(20))
            {
                AddTab(Location.Deserialize(tab.Left), Location.Deserialize(tab.Right), tab.DualPane, tab.ActivePane, select: false);
            }

            if (Tabs.TabItems.Count > 0)
            {
                Tabs.SelectedIndex = Math.Clamp(_session.ActiveTabIndex, 0, Tabs.TabItems.Count - 1);
            }
        }
        else
        {
            var initial = Location.Home;
            if (!string.IsNullOrWhiteSpace(_startupPath))
            {
                if (Directory.Exists(_startupPath))
                {
                    if (PathUtil.TryNormalize(_startupPath, out var normalized))
                    {
                        initial = Location.FromPath(normalized);
                    }
                }
            }

            AddTab(initial);

            if (!string.IsNullOrWhiteSpace(_startupPath) && File.Exists(_startupPath))
            {
                _ = OpenFileFromShellAsync(_startupPath);
            }
        }

        UpdateWindowTitle();
    }

    private async Task OpenFileFromShellAsync(string path)
    {
        try
        {
            await _services.Launcher.OpenAsync(path);
        }
        catch (Exception ex)
        {
            _services.Logger.Warn($"Не удалось открыть файл из командной строки «{path}».", ex);
        }
    }

    private void OnSettingsChanged()
    {
        BuildAccelerators();
        UpdateWindowTitle();
    }

    // ------------------------------------------------------------------
    // Вкладки
    // ------------------------------------------------------------------

    private TabViewItem AddTab(Location left, Location? right = null, bool dualPane = false, int activePane = 0, bool select = true)
    {
        var tab = new TabViewModel(_services, left, right, dualPane, activePane);
        var page = new TabPage(tab, _services) { Host = this };
        var item = new TabViewItem
        {
            Header = tab,
            HeaderTemplate = (DataTemplate)Resources["TabHeaderTemplate"],
            Content = page,
            IsClosable = true
        };

        ToolTipService.SetToolTip(item, tab.AddressTooltip);
        item.ContextFlyout = BuildTabContextMenu(item);

        tab.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TabViewModel.AddressTooltip))
            {
                ToolTipService.SetToolTip(item, tab.AddressTooltip);
            }

            if (ReferenceEquals(item, Tabs.SelectedItem) && args.PropertyName is nameof(TabViewModel.Title) or nameof(TabViewModel.AddressTooltip))
            {
                UpdateWindowTitle();
            }
        };

        _entries.Add(new TabEntry { Tab = tab, Page = page, Item = item });
        Tabs.TabItems.Add(item);
        if (select)
        {
            Tabs.SelectedItem = item;
        }

        UpdateWindowTitle();
        return item;
    }

    private MenuFlyout BuildTabContextMenu(TabViewItem item)
    {
        var flyout = new MenuFlyout();

        var duplicate = new MenuFlyoutItem { Text = "Дублировать вкладку", Icon = new FontIcon { Glyph = "\uE8C8" } };
        duplicate.Click += (_, _) =>
        {
            var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Item, item));
            if (entry != null)
            {
                AddTab(entry.Tab.Left.Location, entry.Tab.Right.Location, entry.Tab.IsDualPane, entry.Tab.ActivePaneIndex);
            }
        };
        flyout.Items.Add(duplicate);

        var close = new MenuFlyoutItem { Text = "Закрыть вкладку", Icon = new FontIcon { Glyph = "\uE711" } };
        close.KeyboardAcceleratorTextOverride = "Ctrl+W";
        close.Click += (_, _) => CloseTab(item);
        flyout.Items.Add(close);

        var closeOthers = new MenuFlyoutItem { Text = "Закрыть другие вкладки" };
        closeOthers.Click += (_, _) => CloseOtherTabs(item);
        flyout.Items.Add(closeOthers);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var newWindow = new MenuFlyoutItem { Text = "Открыть в новом окне", Icon = new FontIcon { Glyph = "\uE8A7" } };
        newWindow.Click += (_, _) =>
        {
            var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Item, item));
            if (entry != null)
            {
                _services.Launcher.OpenNewWindow(entry.Tab.ActivePane.IsFileSystem ? entry.Tab.ActivePane.Location.Path : null);
            }
        };
        flyout.Items.Add(newWindow);

        return flyout;
    }

    private void CloseTab(TabViewItem item)
    {
        var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Item, item));
        if (entry == null)
        {
            return;
        }

        Tabs.TabItems.Remove(item);
        _entries.Remove(entry);
        RememberClosedTab(entry.Tab);
        entry.Page.Dispose();

        if (Tabs.TabItems.Count == 0)
        {
            OwnerWindow?.Close();
            return;
        }

        UpdateWindowTitle();
    }

    private void CloseOtherTabs(TabViewItem keep)
    {
        foreach (var item in Tabs.TabItems.Cast<TabViewItem>().Where(i => !ReferenceEquals(i, keep)).ToList())
        {
            CloseTab(item);
        }
    }

    private void RememberClosedTab(TabViewModel tab)
    {
        _closedTabs.Add(new ClosedTab(tab.Left.Location, tab.Right.Location, tab.IsDualPane, tab.ActivePaneIndex));
        if (_closedTabs.Count > 10)
        {
            _closedTabs.RemoveAt(0);
        }
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
        {
            return;
        }

        var last = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        AddTab(last.Left, last.Right, last.DualPane, last.ActivePane);
    }

    private void OnAddTabButtonClick(TabView sender, object args) => AddTab(Location.Home);

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab != null)
        {
            CloseTab(args.Tab);
        }
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateWindowTitle();

    // ------------------------------------------------------------------
    // Перетаскивание вкладок (tear-out в новое окно)
    // ------------------------------------------------------------------

    private void OnTabTearOutWindowRequested(TabView sender, TabViewTabTearOutWindowRequestedEventArgs args)
    {
        var window = new MainWindow(_services, new SessionState(), null, emptyForTearOut: true);
        window.Activate();
        _tearOutPage = window.Page;
        args.NewWindowId = window.AppWindow.Id;
    }

    private void OnTabTearOutRequested(TabView sender, TabViewTabTearOutRequestedEventArgs args)
    {
        if (_tearOutPage == null)
        {
            return;
        }

        var tabItem = args.Tabs.FirstOrDefault() as TabViewItem;
        if (tabItem == null)
        {
            return;
        }

        var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Item, tabItem));
        if (entry == null)
        {
            return;
        }

        sender.TabItems.Remove(tabItem);
        _entries.Remove(entry);
        var target = _tearOutPage;
        _tearOutPage = null;
        target.AdoptTornOutTab(tabItem);

        if (sender.TabItems.Count == 0)
        {
            OwnerWindow?.Close();
        }
        else
        {
            UpdateWindowTitle();
        }
    }

    private void OnExternalTornOutTabsDropping(TabView sender, TabViewExternalTornOutTabsDroppingEventArgs args)
    {
        // Вкладки из других окон принимаются только в новые окна (см. OnTabTearOutWindowRequested).
        args.AllowDrop = false;
    }

    private void OnExternalTornOutTabsDropped(TabView sender, TabViewExternalTornOutTabsDroppedEventArgs args)
    {
    }

    /// <summary>Принимает вкладку, вырванную из другого окна.</summary>
    public void AdoptTornOutTab(TabViewItem item)
    {
        if (item.Content is not TabPage page || item.Header is not TabViewModel tab)
        {
            return;
        }

        page.Host = this;
        _entries.Add(new TabEntry { Tab = tab, Page = page, Item = item });
        Tabs.TabItems.Add(item);
        Tabs.SelectedItem = item;
        UpdateWindowTitle();
    }

    // ------------------------------------------------------------------
    // ITabPageHost
    // ------------------------------------------------------------------

    public void NewTab() => AddTab(Location.Home);

    public void CloseTab(TabPage page)
    {
        var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Page, page));
        if (entry != null)
        {
            CloseTab(entry.Item);
        }
    }

    public void DuplicateTab(TabPage page)
    {
        var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Page, page));
        if (entry != null)
        {
            AddTab(entry.Tab.Left.Location, entry.Tab.Right.Location, entry.Tab.IsDualPane, entry.Tab.ActivePaneIndex);
        }
    }

    public void RestartElevated(string? path)
    {
        if (_services.Launcher.RestartElevated(path))
        {
            Application.Current.Exit();
        }
    }

    // ------------------------------------------------------------------
    // Горячие клавиши
    // ------------------------------------------------------------------

    private void BuildAccelerators()
    {
        Root.KeyboardAccelerators.Clear();
        _acceleratorCommands.Clear();

        foreach (var (command, gesture) in _services.Settings.Hotkeys)
        {
            if (!HotkeyMap.TryParseGesture(gesture, out var parsed))
            {
                continue;
            }

            var key = ParseVirtualKey(parsed.Key);
            if (key == VirtualKey.None)
            {
                continue;
            }

            var modifiers = VirtualKeyModifiers.None;
            if (parsed.Ctrl) modifiers |= VirtualKeyModifiers.Control;
            if (parsed.Alt) modifiers |= VirtualKeyModifiers.Menu;
            if (parsed.Shift) modifiers |= VirtualKeyModifiers.Shift;
            if (parsed.Win) modifiers |= VirtualKeyModifiers.Windows;

            if (!_acceleratorCommands.TryAdd((key, modifiers), command))
            {
                continue;
            }

            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += OnAcceleratorInvoked;
            Root.KeyboardAccelerators.Add(accelerator);
        }
    }

    private static VirtualKey ParseVirtualKey(string key)
    {
        if (key.Length == 1 && key[0] is >= '0' and <= '9')
        {
            return (VirtualKey)((int)VirtualKey.Number0 + (key[0] - '0'));
        }

        if (key == "Back")
        {
            return VirtualKey.Back;
        }

        return Enum.TryParse<VirtualKey>(key, ignoreCase: true, out var result) ? result : VirtualKey.None;
    }

    private void OnAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!_acceleratorCommands.TryGetValue((sender.Key, sender.Modifiers), out var command))
        {
            return;
        }

        // В текстовых полях не перехватываем команды редактирования и создания.
        if (IsTextInputFocused() && command is HotkeyCommands.Copy or HotkeyCommands.Cut or HotkeyCommands.Paste
                or HotkeyCommands.Rename or HotkeyCommands.Delete or HotkeyCommands.PermanentDelete
                or HotkeyCommands.SelectAll or HotkeyCommands.NewFolder or HotkeyCommands.CopyPath
                or HotkeyCommands.BulkRename)
        {
            return;
        }

        args.Handled = true;
        _ = ExecuteCommandSafeAsync(command);
    }

    private bool IsTextInputFocused()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (focused is TextBox or AutoSuggestBox or RichEditBox or PasswordBox)
        {
            return true;
        }

        var current = focused as DependencyObject;
        while (current != null)
        {
            if (current is TextBox)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private async Task ExecuteCommandSafeAsync(string command)
    {
        try
        {
            await ExecuteCommandAsync(command);
        }
        catch (Exception ex)
        {
            _services.Logger.Error($"Ошибка выполнения команды «{command}».", ex);
        }
    }

    private async Task ExecuteCommandAsync(string command)
    {
        var tab = SelectedTab;
        var page = SelectedPage;
        if (tab == null)
        {
            return;
        }

        var pane = tab.ActivePane;

        switch (command)
        {
            case HotkeyCommands.NewTab:
                AddTab(Location.Home);
                break;
            case HotkeyCommands.CloseTab:
                if (page != null) CloseTab(page);
                break;
            case HotkeyCommands.ReopenTab:
                ReopenClosedTab();
                break;
            case HotkeyCommands.NewFolder:
                await pane.NewFolderAsync();
                break;
            case HotkeyCommands.Rename:
                page?.ActiveFilePane.RenameSelected();
                break;
            case HotkeyCommands.Delete:
                await pane.DeleteSelectionAsync(permanent: false);
                break;
            case HotkeyCommands.PermanentDelete:
                await pane.DeleteSelectionAsync(permanent: true);
                break;
            case HotkeyCommands.Copy:
                pane.CopySelection(cut: false);
                break;
            case HotkeyCommands.Cut:
                pane.CopySelection(cut: true);
                break;
            case HotkeyCommands.Paste:
                pane.PasteAsync();
                break;
            case HotkeyCommands.SelectAll:
                page?.SelectAllInActivePane();
                break;
            case HotkeyCommands.Refresh:
                await pane.RefreshAsync();
                break;
            case HotkeyCommands.Up:
                await pane.GoUpAsync();
                break;
            case HotkeyCommands.Back:
                await pane.GoBackAsync();
                break;
            case HotkeyCommands.Forward:
                await pane.GoForwardAsync();
                break;
            case HotkeyCommands.FocusAddress:
                page?.FocusAddress();
                break;
            case HotkeyCommands.Search:
                page?.FocusSearch();
                break;
            case HotkeyCommands.Properties:
                if (page != null) await page.ActiveFilePane.ShowPropertiesAsync();
                break;
            case HotkeyCommands.CopyPath:
                pane.CopyPathToClipboard();
                break;
            case HotkeyCommands.OpenTerminal:
                if (pane.IsFileSystem)
                {
                    await _services.Launcher.OpenTerminalAsync(pane.Location.Path);
                }

                break;
            case HotkeyCommands.ToggleDualPane:
                tab.ToggleDualPane();
                break;
            case HotkeyCommands.TogglePreview:
                tab.PreviewVisible = !tab.PreviewVisible;
                break;
            case HotkeyCommands.BulkRename:
                if (page != null) await page.ActiveFilePane.OpenBulkRenameAsync();
                break;
            case HotkeyCommands.History:
                if (page != null) await page.OpenHistoryAsync();
                break;
            case HotkeyCommands.ViewDetails:
                pane.SetViewMode("Details");
                break;
            case HotkeyCommands.ViewList:
                pane.SetViewMode("List");
                break;
            case HotkeyCommands.ViewLargeIcons:
                pane.SetViewMode("LargeIcons");
                break;
            case HotkeyCommands.ViewTiles:
                pane.SetViewMode("Tiles");
                break;
        }
    }

    // ------------------------------------------------------------------
    // Сессия и заголовок окна
    // ------------------------------------------------------------------

    public void UpdateWindowTitle()
    {
        if (OwnerWindow == null)
        {
            return;
        }

        var tab = SelectedTab;
        OwnerWindow.Title = tab == null ? "Fluent Files" : $"{tab.Title} — Fluent Files";
    }

    public SessionState CaptureSession()
    {
        var session = new SessionState();

        foreach (var entry in _entries)
        {
            session.Tabs.Add(new SessionTab
            {
                Left = entry.Tab.Left.Location.Serialize(),
                Right = entry.Tab.Right.Location.Serialize(),
                DualPane = entry.Tab.IsDualPane,
                ActivePane = entry.Tab.ActivePaneIndex
            });
        }

        session.ActiveTabIndex = Math.Max(0, Tabs.SelectedIndex);

        if (OwnerWindow != null)
        {
            var size = OwnerWindow.AppWindow.Size;
            var position = OwnerWindow.AppWindow.Position;
            session.WindowWidth = size.Width;
            session.WindowHeight = size.Height;
            session.WindowX = position.X;
            session.WindowY = position.Y;
            session.IsMaximized = OwnerWindow.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        }

        return session;
    }

    public void Dispose()
    {
        _services.SettingsChanged -= OnSettingsChanged;
        foreach (var entry in _entries.ToList())
        {
            entry.Page.Dispose();
        }

        _entries.Clear();
    }
}
