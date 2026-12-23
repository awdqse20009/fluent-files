using FluentFiles.App.Helpers;
using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace FluentFiles.App.Controls;

/// <summary>
/// Левая панель навигации в стиле Проводника: Главная, Галерея, быстрые папки, Этот компьютер с дисками,
/// Сеть, закреплённые папки и Корзина. Поддерживает перетаскивание файлов на папки и диски.
/// </summary>
public sealed partial class NavigationPane : UserControl
{
    private sealed record Row(Location Location, Border SelectionBorder, Border AccentBar);

    private readonly AppServices _services;
    private readonly List<Row> _rows = new();
    private TabViewModel? _tab;
    private FilePaneViewModel? _pane;
    private bool _thisPcExpanded = true;
    private bool _subscribed;

    public NavigationPane(AppServices services)
    {
        _services = services;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void Attach(TabViewModel tab)
    {
        if (_tab != null)
        {
            _tab.ActivePaneChanged -= OnActivePaneChanged;
        }

        DetachPane();
        _tab = tab;
        _tab.ActivePaneChanged += OnActivePaneChanged;
        AttachPane();
        Rebuild();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _services.PinnedFoldersChanged += OnPinnedFoldersChanged;
            _subscribed = true;
        }

        Rebuild();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _services.PinnedFoldersChanged -= OnPinnedFoldersChanged;
            _subscribed = false;
        }
    }

    private void OnPinnedFoldersChanged() => DispatcherQueue.TryEnqueue(Rebuild);

    private void OnActivePaneChanged(object? sender, EventArgs e)
    {
        AttachPane();
        UpdateSelection();
    }

    private void AttachPane()
    {
        _pane = _tab?.ActivePane;
        if (_pane != null)
        {
            _pane.LocationChanged += OnPaneLocationChanged;
        }
    }

    private void DetachPane()
    {
        if (_pane != null)
        {
            _pane.LocationChanged -= OnPaneLocationChanged;
            _pane = null;
        }
    }

    private void OnPaneLocationChanged(object? sender, EventArgs e) => UpdateSelection();

    // ------------------------------------------------------------------
    // Построение панели
    // ------------------------------------------------------------------

    private void Rebuild()
    {
        Root.Children.Clear();
        _rows.Clear();

        AddItem("\uE80F", "Главная", Location.Home);
        AddItem("\uE91B", "Галерея", Location.Gallery);
        AddSeparator();

        foreach (var (glyph, name, path) in _services.KnownFolders.QuickFolders)
        {
            AddItem(glyph, name, Location.FromPath(path), path);
        }

        AddSeparator();
        AddThisPcItem();

        if (_thisPcExpanded)
        {
            foreach (var drive in _services.FileSystem.GetDrives())
            {
                var tooltip = drive.IsReady
                    ? $"{drive.DisplayName}\nСвободно: {Formatting.FormatSize(drive.FreeSpace)} из {Formatting.FormatSize(drive.TotalSize)}"
                    : $"{drive.DisplayName}\nНет носителя";
                AddItem("\uEDA2", drive.DisplayName, Location.FromPath(drive.RootPath), tooltip, isChild: true);
            }
        }

        AddItem("\uE968", "Сеть", Location.Network);

        var pinned = _services.Settings.PinnedFolders.ToList();
        if (pinned.Count > 0)
        {
            AddSeparator();
            AddHeader("Закреплённые папки");
            foreach (var raw in pinned)
            {
                if (!PathUtil.TryNormalize(raw, out var normalized))
                {
                    continue;
                }

                AddItem("\uE840", PathUtil.GetDisplayName(normalized), Location.FromPath(normalized), normalized, pinnedPath: normalized);
            }
        }

        AddSeparator();
        AddItem("\uE74D", "Корзина", Location.RecycleBin);

        UpdateSelection();
    }

    private void AddItem(string glyph, string text, Location location, string? tooltip = null, string? pinnedPath = null, bool isChild = false)
    {
        var (container, button, selectionBorder, accentBar) = CreateRowShell(location, isChild ? 28 : 10);

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Width = 20,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0)
        };

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(icon);
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        button.Content = content;
        AutomationProperties.SetName(button, text);

        if (tooltip != null)
        {
            ToolTipService.SetToolTip(button, tooltip);
        }

        button.Click += async (_, _) =>
        {
            if (_tab != null)
            {
                await _tab.ActivePane.NavigateAsync(location);
            }
        };

        if (pinnedPath != null)
        {
            var flyout = new MenuFlyout();

            var unpin = new MenuFlyoutItem { Text = "Открепить от боковой панели", Icon = new FontIcon { Glyph = "\uE77A" } };
            unpin.Click += (_, _) => _services.UnpinFolder(pinnedPath);
            flyout.Items.Add(unpin);

            var copyPath = new MenuFlyoutItem { Text = "Копировать путь", Icon = new FontIcon { Glyph = "\uE8C8" } };
            copyPath.Click += (_, _) =>
            {
                try
                {
                    _services.Clipboard.SetText(pinnedPath);
                }
                catch (Exception)
                {
                    // Буфер обмена недоступен.
                }
            };
            flyout.Items.Add(copyPath);

            button.ContextFlyout = flyout;
        }

        Root.Children.Add(container);
        _rows.Add(new Row(location, selectionBorder, accentBar));
    }

    private void AddThisPcItem()
    {
        var location = Location.ThisPc;
        var (container, button, selectionBorder, accentBar) = CreateRowShell(location, 10);

        var icon = new FontIcon
        {
            Glyph = "\uE977",
            FontSize = 16,
            Width = 20,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var label = new TextBlock
        {
            Text = "Этот компьютер",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0)
        };

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(icon);
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        button.Content = content;
        AutomationProperties.SetName(button, "Этот компьютер");

        button.Click += async (_, _) =>
        {
            if (_tab != null)
            {
                await _tab.ActivePane.NavigateAsync(Location.ThisPc);
            }
        };

        var expand = new Button
        {
            Style = (Style)Application.Current.Resources["IconButtonStyle"],
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
            Content = new FontIcon { Glyph = _thisPcExpanded ? "\uE70D" : "\uE76C", FontSize = 10 }
        };
        ToolTipService.SetToolTip(expand, _thisPcExpanded ? "Свернуть список дисков" : "Развернуть список дисков");
        expand.Click += (_, _) =>
        {
            _thisPcExpanded = !_thisPcExpanded;
            Rebuild();
        };

        container.Children.Add(expand);
        Root.Children.Add(container);
        _rows.Add(new Row(location, selectionBorder, accentBar));
    }

    private (Grid Container, Button Button, Border SelectionBorder, Border AccentBar) CreateRowShell(Location location, double leftPadding)
    {
        var selectionBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = ThemeBrushes.Get("SubtleFillColorSecondaryBrush", Color.FromArgb(34, 128, 128, 128)),
            Opacity = 0,
            Height = 34
        };

        var accentBar = new Border
        {
            Width = 3,
            Height = 18,
            CornerRadius = new CornerRadius(2),
            Background = ThemeBrushes.Get("AccentFillColorDefaultBrush", Color.FromArgb(255, 0, 120, 212)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 0, 0),
            Opacity = 0
        };

        var button = new Button
        {
            Style = (Style)Application.Current.Resources["ToolbarButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = 34,
            Padding = new Thickness(leftPadding, 0, 8, 0),
            Tag = location
        };

        var container = new Grid { Tag = location };
        container.Children.Add(selectionBorder);
        container.Children.Add(accentBar);
        container.Children.Add(button);

        return (container, button, selectionBorder, accentBar);
    }

    private void AddSeparator()
    {
        Root.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(6, 5, 6, 5),
            Background = ThemeBrushes.Get("DividerStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128)),
            Opacity = 0.8
        });
    }

    private void AddHeader(string text)
    {
        Root.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            Opacity = 0.7,
            Margin = new Thickness(12, 8, 8, 2),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
    }

    private void UpdateSelection()
    {
        var active = _tab?.ActivePane.Location;

        foreach (var row in _rows)
        {
            var selected = active != null && (row.Location.Kind == LocationKind.FileSystem && active.Kind == LocationKind.FileSystem
                ? PathUtil.PathEquals(row.Location.Path, active.Path)
                : row.Location == active);

            row.SelectionBorder.Opacity = selected ? 1 : 0;
            row.AccentBar.Opacity = selected ? 1 : 0;
        }
    }

    // ------------------------------------------------------------------
    // Перетаскивание файлов на элементы панели
    // ------------------------------------------------------------------

    private static Location? FindLocation(object? originalSource)
    {
        var current = originalSource as DependencyObject;
        while (current != null)
        {
            if (current is FrameworkElement { Tag: Location location })
            {
                return location;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var location = FindLocation(e.OriginalSource);
        if (location is not { IsFileSystem: true } || !DropHelper.CanAccept(e))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }

        var internalPaths = DropHelper.GetInternalPaths(e);
        var move = internalPaths.Count > 0 && internalPaths.All(p => _services.FileSystem.IsSameVolume(p, location.Path));

        e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"{(move ? "Переместить" : "Копировать")} в «{PathUtil.GetDisplayName(location.Path)}»";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        var location = FindLocation(e.OriginalSource);
        if (location is not { IsFileSystem: true })
        {
            return;
        }

        var (paths, isInternal) = await DropHelper.GetPathsAsync(e);
        DropHelper.EnqueueDrop(_services, paths, location.Path, isInternal);
        e.Handled = true;
    }
}
