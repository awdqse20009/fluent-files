using System.ComponentModel;
using FluentFiles.App.Helpers;
using FluentFiles.App.Interop;
using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.App.Views.Dialogs;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Filtering;
using FluentFiles.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;

namespace FluentFiles.App.Controls;

/// <summary>
/// Панель списка файлов: виртуализированный ListView с четырьмя режимами вида, заголовками колонок,
/// выделением рамкой, drag-and-drop, встроенным переименованием и контекстным меню в стиле Windows 11.
/// </summary>
public sealed partial class FilePane : UserControl
{
    private readonly AppServices _services;
    private readonly FilePaneViewModel _vm;
    private CollectionViewSource? _groupedSource;
    private bool _updatingSelection;
    private FileItemViewModel? _editingItem;

    // Выделение рамкой
    private bool _bandActive;
    private bool _bandAdditive;
    private Point _bandStart;
    private uint _bandPointerId;
    private readonly HashSet<FileItemViewModel> _bandSelected = new();
    private HashSet<FileItemViewModel> _bandBase = new();

    public FilePane(FilePaneViewModel vm, AppServices services)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();

        FileList.ItemsSource = _vm.VisibleItems;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.ViewRebuilt += OnViewRebuilt;

        FileList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnListPointerPressed), true);
        FileList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnListPointerMoved), true);
        FileList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnListPointerReleased), true);
        FileList.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnListPointerCanceled), true);
        FileList.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnListPointerCaptureLost), true);
        FileList.ContextRequested += OnListContextRequested;
        AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnPaneKeyDown), true);

        ApplyViewMode();
        UpdateOverlays();
        UpdateHeaderSortIndicators();
    }

    public FilePaneViewModel ViewModel => _vm;

    // ------------------------------------------------------------------
    // Реакция на изменения ViewModel
    // ------------------------------------------------------------------

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FilePaneViewModel.VisibleItems):
            case nameof(FilePaneViewModel.Groups):
                UpdateItemsSource();
                break;
            case nameof(FilePaneViewModel.IsLoading):
            case nameof(FilePaneViewModel.HasError):
            case nameof(FilePaneViewModel.ErrorMessage):
                UpdateOverlays();
                break;
            case nameof(FilePaneViewModel.EffectiveViewMode):
                ApplyViewMode();
                break;
            case nameof(FilePaneViewModel.IsRecycleEmpty):
            case nameof(FilePaneViewModel.IsFiltered):
                UpdateOverlays();
                break;
            case nameof(FilePaneViewModel.Sort):
                UpdateHeaderSortIndicators();
                break;
        }
    }

    private void OnViewRebuilt(object? sender, EventArgs e)
    {
        _editingItem = null;
        UpdateItemsSource();
        UpdateOverlays();
        UpdateHeaderSortIndicators();

        var pending = _vm.ConsumePendingSelection();
        if (pending is { } selection)
        {
            SelectPath(selection.Path, selection.Rename);
        }
    }

    private void ApplyViewMode()
    {
        var mode = _vm.EffectiveViewMode;
        HeaderRow.Visibility = mode == "Details" ? Visibility.Visible : Visibility.Collapsed;

        var resources = Resources;
        FileList.ItemTemplate = (DataTemplate)resources[mode switch
        {
            "List" => "ListTemplate",
            "LargeIcons" => "LargeIconTemplate",
            "Tiles" => "TileTemplate",
            _ => "DetailsTemplate"
        }];

        FileList.ItemContainerStyle = (Style)resources[mode is "LargeIcons" or "Tiles" ? "GridItemStyle" : "RowItemStyle"];
        FileList.ItemsPanel = (ItemsPanelTemplate)resources[mode switch
        {
            "LargeIcons" => "WrapIconsPanel",
            "Tiles" => "WrapTilesPanel",
            _ => "StackItemsPanel"
        }];

        UpdateHeaderSortIndicators();
    }

    private void UpdateItemsSource()
    {
        _updatingSelection = true;
        try
        {
            if (_vm.UseGrouping && _vm.Groups.Count > 0)
            {
                _groupedSource = new CollectionViewSource { IsSourceGrouped = true, Source = _vm.Groups };
                FileList.ItemsSource = _groupedSource.View;
            }
            else
            {
                _groupedSource = null;
                FileList.ItemsSource = _vm.VisibleItems;
            }
        }
        finally
        {
            _updatingSelection = false;
        }

        UpdateOverlays();
    }

    private void UpdateOverlays()
    {
        LoadingOverlay.Visibility = _vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        LoadingRing.IsActive = _vm.IsLoading;

        ErrorBar.IsOpen = _vm.HasError;
        if (_vm.HasError)
        {
            ErrorBar.Message = _vm.ErrorMessage ?? string.Empty;
        }

        if (_vm.IsRecycleEmpty)
        {
            EmptyText.Text = "Корзина пуста";
            EmptyText.Visibility = Visibility.Visible;
        }
        else if (!_vm.IsLoading && !_vm.HasError && _vm.VisibleItems.Count == 0)
        {
            EmptyText.Text = _vm.IsFiltered
                ? "Нет элементов, соответствующих условиям поиска или фильтра."
                : _vm.IsSearchResults ? "Ничего не найдено." : "Эта папка пуста.";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnErrorBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => _vm.DismissError();

    private void UpdateHeaderSortIndicators()
    {
        var sort = _vm.Sort;

        static void Apply(FontIcon icon, SortField field, SortDescription sort)
        {
            if (sort.Field == field)
            {
                icon.Visibility = Visibility.Visible;
                icon.Glyph = sort.Descending ? "\uE70D" : "\uE70E";
            }
            else
            {
                icon.Visibility = Visibility.Collapsed;
            }
        }

        Apply(SortIconName, SortField.Name, sort);
        Apply(SortIconModified, SortField.Modified, sort);
        Apply(SortIconType, SortField.Type, sort);
        Apply(SortIconSize, SortField.Size, sort);
    }

    private void OnHeaderNameClick(object sender, RoutedEventArgs e) => _vm.ToggleSort(SortField.Name);

    private void OnHeaderModifiedClick(object sender, RoutedEventArgs e) => _vm.ToggleSort(SortField.Modified);

    private void OnHeaderTypeClick(object sender, RoutedEventArgs e) => _vm.ToggleSort(SortField.Type);

    private void OnHeaderSizeClick(object sender, RoutedEventArgs e) => _vm.ToggleSort(SortField.Size);

    // ------------------------------------------------------------------
    // Значки, выделение
    // ------------------------------------------------------------------

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            return;
        }

        if (args.Item is FileItemViewModel item)
        {
            _ = _vm.RequestIconAsync(item);
        }
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection)
        {
            return;
        }

        var selected = new List<FileItemViewModel>();
        foreach (var item in FileList.SelectedItems)
        {
            if (item is FileItemViewModel vm)
            {
                selected.Add(vm);
            }
        }

        var focused = FileList.SelectedItem as FileItemViewModel ?? selected.FirstOrDefault();
        _vm.SetSelection(selected, focused);
    }

    private void DeselectAll()
    {
        if (FileList.Items.Count == 0)
        {
            return;
        }

        FileList.DeselectRange(new ItemIndexRange(0, (uint)FileList.Items.Count));
    }

    private void SelectOnly(FileItemViewModel item)
    {
        _updatingSelection = true;
        try
        {
            DeselectAll();
            FileList.SelectedItems.Add(item);
        }
        finally
        {
            _updatingSelection = false;
        }

        _vm.SetSelection(new[] { item }, item);
    }

    private void SelectPath(string path, bool rename)
    {
        var item = _vm.VisibleItems.FirstOrDefault(vm => string.Equals(vm.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            return;
        }

        SelectOnly(item);
        FileList.ScrollIntoView(item);

        if (rename)
        {
            DispatcherQueue.TryEnqueue(() => BeginRename(item));
        }
    }

    // ------------------------------------------------------------------
    // Открытие и клавиатура
    // ------------------------------------------------------------------

    private async void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var item = FindItemFromSource(e.OriginalSource as DependencyObject, out var fromTextBox);
        if (fromTextBox || item == null)
        {
            return;
        }

        await _vm.OpenItemAsync(item);
    }

    private static bool IsKeyDown(VirtualKey key) => (NativeMethods.GetKeyState((int)key) & 0x8000) != 0;

    private async void OnPaneKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || _editingItem != null)
        {
            return;
        }

        var ctrl = IsKeyDown(VirtualKey.Control);
        var shift = IsKeyDown(VirtualKey.Shift);
        var alt = IsKeyDown(VirtualKey.Menu);

        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                if (alt)
                {
                    await ShowPropertiesAsync();
                }
                else if (_vm.FocusedItem != null)
                {
                    await _vm.OpenItemAsync(_vm.FocusedItem);
                }

                break;

            case VirtualKey.Back:
                if (!ctrl && !shift && !alt)
                {
                    e.Handled = true;
                    await _vm.GoUpAsync();
                }

                break;

            case VirtualKey.Delete:
                if (_vm.SelectedItems.Count > 0)
                {
                    e.Handled = true;
                    await _vm.DeleteSelectionAsync(permanent: shift);
                }

                break;

            case VirtualKey.F2:
                if (_vm.CanRename && _vm.SelectedItems.Count == 1)
                {
                    e.Handled = true;
                    BeginRename(_vm.SelectedItems[0]);
                }

                break;

            case VirtualKey.F4:
                if (_vm.CanRename && _vm.SelectedItems.Count > 0)
                {
                    e.Handled = true;
                    await OpenBulkRenameAsync();
                }

                break;

            case VirtualKey.F5:
                e.Handled = true;
                await _vm.RefreshAsync();
                break;

            case VirtualKey.C when ctrl && shift:
                e.Handled = true;
                _vm.CopyPathToClipboard();
                break;

            case VirtualKey.C when ctrl:
                e.Handled = true;
                _vm.CopySelection(cut: false);
                break;

            case VirtualKey.X when ctrl:
                e.Handled = true;
                _vm.CopySelection(cut: true);
                break;

            case VirtualKey.V when ctrl:
                e.Handled = true;
                _vm.PasteAsync();
                break;

            case VirtualKey.A when ctrl:
                e.Handled = true;
                FileList.SelectAll();
                break;
        }
    }

    // ------------------------------------------------------------------
    // Встроенное переименование
    // ------------------------------------------------------------------

    public void RenameSelected()
    {
        if (_vm.CanRename && _vm.SelectedItems.Count == 1)
        {
            BeginRename(_vm.SelectedItems[0]);
        }
    }

    private void BeginRename(FileItemViewModel item)
    {
        if (!_vm.CanRename || item.IsDrive || item.IsRecycleItem)
        {
            return;
        }

        if (_editingItem != null && !ReferenceEquals(_editingItem, item))
        {
            CancelEditing();
        }

        _editingItem = item;
        item.BeginEdit();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (FileList.ContainerFromItem(item) is not DependencyObject container)
            {
                return;
            }

            var box = FindDescendant<TextBox>(container, tb => tb.Name == "RenameBox");
            if (box != null)
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
        });
    }

    private void OnRenameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        var item = box.DataContext as FileItemViewModel ?? _editingItem;
        if (item == null)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitEditing(item, box.Text);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelEditing();
        }
    }

    private void OnRenameLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        var item = box.DataContext as FileItemViewModel ?? _editingItem;
        if (item == null || !ReferenceEquals(_editingItem, item))
        {
            return;
        }

        CommitEditing(item, box.Text);
    }

    private void CommitEditing(FileItemViewModel item, string text)
    {
        if (!ReferenceEquals(_editingItem, item))
        {
            return;
        }

        _editingItem = null;
        RunSafe(() => _vm.CommitRenameAsync(item, text));
    }

    private void CancelEditing()
    {
        if (_editingItem == null)
        {
            return;
        }

        _editingItem.CancelEdit();
        _editingItem = null;
    }

    // ------------------------------------------------------------------
    // Выделение рамкой (rubber band)
    // ------------------------------------------------------------------

    private void OnListPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editingItem != null)
        {
            return;
        }

        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var hit = FindItemFromSource(e.OriginalSource as DependencyObject, out _);
        if (hit != null)
        {
            return; // Обычный клик по элементу обрабатывает ListView.
        }

        _bandActive = true;
        _bandPointerId = e.Pointer.PointerId;
        _bandStart = ClampToList(point.Position);
        _bandAdditive = IsKeyDown(VirtualKey.Control);
        _bandSelected.Clear();
        _bandBase = _bandAdditive ? new HashSet<FileItemViewModel>(_vm.SelectedItems) : new HashSet<FileItemViewModel>();

        if (!_bandAdditive)
        {
            _updatingSelection = true;
            try
            {
                DeselectAll();
            }
            finally
            {
                _updatingSelection = false;
            }

            _vm.SetSelection(Array.Empty<FileItemViewModel>(), null);
        }

        RubberBandCanvas.Visibility = Visibility.Visible;
        UpdateBandRect(_bandStart, _bandStart);
        FileList.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_bandActive || e.Pointer.PointerId != _bandPointerId)
        {
            return;
        }

        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            EndBand(e.Pointer);
            return;
        }

        var current = ClampToList(point.Position);
        UpdateBandRect(_bandStart, current);

        var band = new Rect(
            Math.Min(_bandStart.X, current.X),
            Math.Min(_bandStart.Y, current.Y),
            Math.Abs(current.X - _bandStart.X),
            Math.Abs(current.Y - _bandStart.Y));
        UpdateBandSelection(band);
        e.Handled = true;
    }

    private void OnListPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_bandActive && e.Pointer.PointerId == _bandPointerId)
        {
            EndBand(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnListPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_bandActive)
        {
            EndBand(e.Pointer);
        }
    }

    private void OnListPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_bandActive)
        {
            _bandActive = false;
            RubberBandCanvas.Visibility = Visibility.Collapsed;
            _bandSelected.Clear();
            _bandBase.Clear();
        }
    }

    private Point ClampToList(Point point) => new(
        Math.Clamp(point.X, 0, Math.Max(0, FileList.ActualWidth)),
        Math.Clamp(point.Y, 0, Math.Max(0, FileList.ActualHeight)));

    private void UpdateBandRect(Point a, Point b)
    {
        RubberBandRect.Width = Math.Abs(b.X - a.X);
        RubberBandRect.Height = Math.Abs(b.Y - a.Y);
        Canvas.SetLeft(RubberBandRect, Math.Min(a.X, b.X));
        Canvas.SetTop(RubberBandRect, Math.Min(a.Y, b.Y));
    }

    private void UpdateBandSelection(Rect band)
    {
        var current = new HashSet<FileItemViewModel>();

        if (band.Width > 1 || band.Height > 1)
        {
            var panel = FileList.ItemsPanelRoot;
            if (panel != null)
            {
                foreach (var child in panel.Children)
                {
                    if (child is not ListViewItem container || container.Visibility != Visibility.Visible)
                    {
                        continue;
                    }

                    var transform = container.TransformToVisual(FileList);
                    var origin = transform.TransformPoint(new Point(0, 0));
                    var bounds = new Rect(origin.X, origin.Y, container.ActualWidth, container.ActualHeight);
                    if (bounds.Width <= 0 || bounds.Height <= 0 || !RectsIntersect(bounds, band))
                    {
                        continue;
                    }

                    if (FileList.ItemFromContainer(container) is FileItemViewModel item)
                    {
                        current.Add(item);
                    }
                }
            }
        }

        foreach (var item in _bandSelected.ToList())
        {
            if (!current.Contains(item) && !_bandBase.Contains(item))
            {
                FileList.SelectedItems.Remove(item);
            }
        }

        foreach (var item in current)
        {
            if (!FileList.SelectedItems.Contains(item))
            {
                FileList.SelectedItems.Add(item);
            }
        }

        _bandSelected.Clear();
        foreach (var item in current)
        {
            _bandSelected.Add(item);
        }
    }

    private static bool RectsIntersect(Rect a, Rect b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    private void EndBand(Pointer pointer)
    {
        if (!_bandActive)
        {
            return;
        }

        _bandActive = false;
        RubberBandCanvas.Visibility = Visibility.Collapsed;
        RubberBandRect.Width = 0;
        RubberBandRect.Height = 0;
        _bandSelected.Clear();
        _bandBase.Clear();
        FileList.ReleasePointerCapture(pointer);
    }

    // ------------------------------------------------------------------
    // Drag-and-drop
    // ------------------------------------------------------------------

    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var paths = new List<string>();
        foreach (var item in e.Items)
        {
            if (item is FileItemViewModel { IsDrive: false, IsRecycleItem: false } vm)
            {
                paths.Add(vm.FullPath);
            }
        }

        if (paths.Count == 0)
        {
            e.Cancel = true;
            return;
        }

        var joined = string.Join("\n", paths);
        e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        e.Data.Properties[DropHelper.PathsFormat] = joined;
        e.Data.SetData(DropHelper.PathsFormat, joined);

        // Для внешних приложений (Проводник и др.) отдаём стандартный формат StorageItems по требованию.
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, request =>
        {
            var deferral = request.GetDeferral();
            _ = FillStorageItemsAsync(request, paths.Take(200).ToList(), deferral);
        });
    }

    private async Task FillStorageItemsAsync(DataProviderRequest request, List<string> paths, DataProviderDeferral deferral)
    {
        try
        {
            var items = new List<IStorageItem>();
            foreach (var path in paths)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        items.Add(await StorageFolder.GetFolderFromPathAsync(path));
                    }
                    else if (File.Exists(path))
                    {
                        items.Add(await StorageFile.GetFileFromPathAsync(path));
                    }
                }
                catch (Exception)
                {
                    // Пропускаем элемент, который не удалось открыть оболочке.
                }
            }

            await _services.Ui.EnqueueAsync(() => request.SetData(items));
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Не удалось подготовить StorageItems для drag-and-drop.", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private string? ResolveDropTargetFolder(DependencyObject? source)
    {
        var overItem = FindItemFromSource(source, out _);

        if (overItem != null)
        {
            if (overItem.IsRecycleItem)
            {
                return null;
            }

            if (overItem.IsDirectory && (overItem.Drive != null || _vm.IsFileSystem || _vm.IsHome))
            {
                return overItem.FullPath;
            }

            return null; // Бросать на файл нельзя.
        }

        return _vm.IsFileSystem ? _vm.Location.Path : null;
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        if (!DropHelper.CanAccept(e))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        var target = ResolveDropTargetFolder(e.OriginalSource as DependencyObject);
        if (target == null)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }

        var internalPaths = DropHelper.GetInternalPaths(e);
        var move = internalPaths.Count > 0 && internalPaths.All(p => _services.FileSystem.IsSameVolume(p, target));

        e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"{(move ? "Переместить" : "Копировать")} в «{PathUtil.GetDisplayName(target)}»";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
        e.Handled = true;
    }

    private async void OnListDrop(object sender, DragEventArgs e)
    {
        var target = ResolveDropTargetFolder(e.OriginalSource as DependencyObject);
        if (target == null)
        {
            return;
        }

        var (paths, isInternal) = await DropHelper.GetPathsAsync(e);

        // Нельзя копировать/перемещать папку в саму себя или вложенную папку.
        paths = paths
            .Where(p => !(Directory.Exists(p) && (PathUtil.PathEquals(p, target) || PathUtil.IsSubPathOf(target, p))))
            .ToList();

        DropHelper.EnqueueDrop(_services, paths, target, isInternal);
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Контекстное меню
    // ------------------------------------------------------------------

    private void OnListContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var hit = FindItemFromSource(args.OriginalSource as DependencyObject, out _);

        if (hit != null && !_vm.SelectedItems.Contains(hit))
        {
            SelectOnly(hit);
        }

        var menu = hit != null ? BuildItemMenu() : BuildBackgroundMenu();
        if (menu.Items.Count == 0)
        {
            args.Handled = true;
            return;
        }

        FileList.ContextFlyout = menu;
        if (args.TryGetPosition(FileList, out var position))
        {
            menu.ShowAt(FileList, new FlyoutShowOptions { Position = position, ShowMode = FlyoutShowMode.Standard });
        }
        else
        {
            menu.ShowAt(FileList);
        }

        args.Handled = true;
    }

    private MenuFlyout BuildItemMenu()
    {
        var menu = new MenuFlyout();
        var selected = _vm.SelectedItems.Where(vm => !vm.IsDrive).ToList();
        if (selected.Count == 0)
        {
            return BuildBackgroundMenu();
        }

        if (selected.All(vm => vm.IsRecycleItem))
        {
            var single = selected.Count == 1 ? selected[0] : null;
            menu.Items.Add(MenuItem("Восстановить", "\uE777", () => RunSafe(() => _vm.RestoreRecycleItemAsync(single!)), single != null));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Удалить навсегда", "\uE74D", () => RunSafe(() => _vm.DeleteSelectionAsync(permanent: true)), true, "Shift+Delete"));
            return menu;
        }

        var first = selected[0];
        var singleItem = selected.Count == 1 ? first : null;
        var canFileOps = _vm.CanRename;
        var allFiles = selected.All(vm => !vm.IsDirectory && !vm.IsRecycleItem);
        var realItems = selected.Where(vm => !vm.IsRecycleItem).ToList();

        menu.Items.Add(MenuItem("Открыть", first.IsDirectory ? "\uE838" : "\uE8E5", () => RunSafe(() => _vm.OpenItemAsync(first)), singleItem != null, "Enter"));

        if (singleItem is { IsDirectory: false, IsRecycleItem: false })
        {
            menu.Items.Add(MenuItem("Открыть с помощью", "\uE8D7", () => RunSafe(() => _services.Launcher.OpenWithAsync(singleItem.FullPath))));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Вырезать", "\uE8C6", () => _vm.CopySelection(cut: true), canFileOps && realItems.Count > 0, "Ctrl+X"));
        menu.Items.Add(MenuItem("Копировать", "\uE8C8", () => _vm.CopySelection(cut: false), canFileOps && realItems.Count > 0, "Ctrl+C"));
        menu.Items.Add(MenuItem("Копировать путь", "\uE8C8", () => _vm.CopyPathToClipboard(), true, "Ctrl+Shift+C"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Переименовать", "\uE8AC", () => RenameSelected(), canFileOps && singleItem != null, "F2"));
        menu.Items.Add(MenuItem("Поделиться", "\uE72D", () => RunSafe(() => ShareSelectedAsync()), singleItem is { IsDirectory: false, IsRecycleItem: false }));

        if (singleItem != null && singleItem.IsDirectory && (canFileOps || _vm.IsHome))
        {
            var pinned = _services.IsPinned(singleItem.FullPath);
            menu.Items.Add(MenuItem(
                pinned ? "Открепить от боковой панели" : "Закрепить в боковой панели",
                pinned ? "\uE77A" : "\uE718",
                () => _services.TogglePinnedFolder(singleItem.FullPath)));
        }

        menu.Items.Add(MenuItem("Удалить", "\uE74D", () => RunSafe(() => _vm.DeleteSelectionAsync(permanent: false)), canFileOps && realItems.Count > 0, "Delete"));
        menu.Items.Add(new MenuFlyoutSeparator());

        menu.Items.Add(MenuItem("Массовое переименование…", "\uE8AC", () => RunSafe(() => OpenBulkRenameAsync()), canFileOps && realItems.Count > 0, "F4"));
        menu.Items.Add(MenuItem("Хэш SHA-256…", "\uE943", () => RunSafe(() => ComputeHashAsync()), realItems.Any(vm => !vm.IsDirectory)));
        menu.Items.Add(MenuItem("Сравнить файлы", "\uE8AB", () => RunSafe(() => CompareSelectedFilesAsync()), realItems.Count == 2 && realItems.All(vm => !vm.IsDirectory)));

        if (singleItem is { IsDirectory: false, IsRecycleItem: false, IsDrive: false })
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Свойства", "\uE8A7", () => RunSafe(() => ShowPropertiesAsync()), true, "Alt+Enter"));
        }

        return menu;
    }

    private MenuFlyout BuildBackgroundMenu()
    {
        var menu = new MenuFlyout();

        if (_vm.IsRecycleBin)
        {
            menu.Items.Add(MenuItem("Очистить корзину", "\uE74D", () => RunSafe(() => _vm.EmptyRecycleBinAsync()), _vm.VisibleItems.Count > 0));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Обновить", "\uE72C", () => RunSafe(() => _vm.RefreshAsync()), true, "F5"));
            return menu;
        }

        var fileSystem = _vm.IsFileSystem;

        menu.Items.Add(MenuItem("Вставить", "\uE77F", () => _vm.PasteAsync(), fileSystem && _vm.CanPaste(), "Ctrl+V"));

        var create = new MenuFlyoutSubItem
        {
            Text = "Создать",
            Icon = new FontIcon { Glyph = "\uE710" },
            IsEnabled = fileSystem
        };
        create.Items.Add(MenuItem("Папку", "\uE8F4", () => RunSafe(() => _vm.NewFolderAsync()), fileSystem, "Ctrl+Shift+N"));
        create.Items.Add(MenuItem("Текстовый документ", "\uE8A5", () => RunSafe(() => _vm.NewTextDocumentAsync()), fileSystem));
        menu.Items.Add(create);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Обновить", "\uE72C", () => RunSafe(() => _vm.RefreshAsync()), true, "F5"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Открыть терминал", "\uE756", () => RunSafe(() => _services.Launcher.OpenTerminalAsync(_vm.Location.Path)), fileSystem));
        menu.Items.Add(MenuItem("Сравнить папки…", "\uE8AB", () => RunSafe(() => CompareFoldersAsync()), fileSystem));
        return menu;
    }

    private static MenuFlyoutItem MenuItem(string text, string glyph, Action action, bool enabled = true, string? accelerator = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
            IsEnabled = enabled
        };

        if (accelerator != null)
        {
            item.KeyboardAcceleratorTextOverride = accelerator;
        }

        item.Click += (_, _) => action();
        return item;
    }

    // ------------------------------------------------------------------
    // Команды, открывающие диалоги / оболочку
    // ------------------------------------------------------------------

    public async Task ShowPropertiesAsync()
    {
        var item = _vm.FocusedItem;
        if (item == null || item.IsDrive || item.IsRecycleItem)
        {
            return;
        }

        try
        {
            await _services.Launcher.ShowPropertiesAsync(App.ActiveWindowHandle, item.FullPath);
        }
        catch (Exception ex)
        {
            _vm.ShowError((ex as FileSystemException ?? FileErrorMapper.Map(ex, item.FullPath)).UserMessage);
        }
    }

    public async Task ShareSelectedAsync()
    {
        var paths = _vm.SelectedItems
            .Where(vm => !vm.IsDirectory && !vm.IsRecycleItem)
            .Select(vm => vm.FullPath)
            .ToList();

        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            await _services.Launcher.ShowShareUIAsync(App.ActiveWindowHandle, paths);
        }
        catch (Exception ex)
        {
            _vm.ShowError((ex as FileSystemException ?? FileErrorMapper.Map(ex)).UserMessage);
        }
    }

    public async Task OpenBulkRenameAsync()
    {
        if (!_vm.CanRename)
        {
            return;
        }

        var entries = _vm.SelectedItems
            .Where(vm => !vm.IsDrive && !vm.IsRecycleItem)
            .Select(vm => vm.Entry)
            .ToList();

        if (entries.Count == 0)
        {
            return;
        }

        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var dialog = new BulkRenameDialog(entries, _services) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    public async Task ComputeHashAsync()
    {
        var files = _vm.SelectedItems
            .Where(vm => !vm.IsDirectory && !vm.IsDrive && !vm.IsRecycleItem)
            .Select(vm => vm.FullPath)
            .ToList();

        if (files.Count == 0)
        {
            return;
        }

        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var dialog = new HashDialog(files, _services, comparisonMode: false) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    public async Task CompareSelectedFilesAsync()
    {
        var files = _vm.SelectedItems
            .Where(vm => !vm.IsDirectory && !vm.IsDrive && !vm.IsRecycleItem)
            .Select(vm => vm.FullPath)
            .ToList();

        if (files.Count != 2)
        {
            return;
        }

        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var dialog = new HashDialog(files, _services, comparisonMode: true) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    public async Task CompareFoldersAsync(string? otherFolder = null)
    {
        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var left = _vm.IsFileSystem ? _vm.Location.Path : string.Empty;
        var right = otherFolder ?? string.Empty;
        var dialog = new FolderCompareDialog(left, right, _services) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    public void SelectAllItems() => FileList.SelectAll();

    private void RunSafe(Func<Task> action)
    {
        _ = RunSafeAsync(action);
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Ошибка выполнения команды.", ex);
            _vm.ShowError((ex as FileSystemException ?? FileErrorMapper.Map(ex)).UserMessage);
        }
    }

    // ------------------------------------------------------------------
    // Вспомогательные методы визуального дерева
    // ------------------------------------------------------------------

    private FileItemViewModel? FindItemFromSource(DependencyObject? source, out bool fromTextBox)
    {
        fromTextBox = false;
        var current = source;

        while (current != null)
        {
            if (current is TextBox)
            {
                fromTextBox = true;
            }

            if (current is ListViewItem container)
            {
                return FileList.ItemFromContainer(container) as FileItemViewModel;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> predicate)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var result = FindDescendant(child, predicate);
            if (result != null)
            {
                return result;
            }
        }

        return null;
    }
}
