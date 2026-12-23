using System.ComponentModel;
using FluentFiles.App.Controls;
using FluentFiles.App.Helpers;
using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.App.Views.Dialogs;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Filtering;
using FluentFiles.Core.Operations;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace FluentFiles.App.Views;

/// <summary>Содержимое вкладки: командная строка, навигация, панели файлов, предпросмотр и строка состояния.</summary>
public sealed partial class TabPage : UserControl
{
    private readonly TabViewModel _tab;
    private readonly AppServices _services;
    private readonly AddressBar _address;
    private readonly NavigationPane _nav;
    private readonly PreviewPane _preview;
    private readonly FilePane _leftPane;
    private readonly FilePane _rightPane;

    private bool _syncingSearch;
    private bool _initialized;
    private Flyout? _operationsFlyout;
    private bool _disposed;

    public TabPage(TabViewModel tab, AppServices services)
    {
        _tab = tab ?? throw new ArgumentNullException(nameof(tab));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();

        _address = new AddressBar(services);
        AddressHost.Content = _address;
        _nav = new NavigationPane(services);
        NavHost.Content = _nav;

        _leftPane = new FilePane(tab.Left, services);
        LeftPaneHost.Child = _leftPane;
        _rightPane = new FilePane(tab.Right, services);
        RightPaneHost.Child = _rightPane;

        _preview = new PreviewPane(services);
        PreviewHost.Content = _preview;

        _address.Attach(tab);
        _nav.Attach(tab);

        tab.PropertyChanged += OnTabPropertyChanged;
        tab.ActivePaneChanged += OnActivePaneChanged;
        tab.SelectionChanged += OnTabSelectionChanged;
        tab.Left.PropertyChanged += OnPanePropertyChanged;
        tab.Right.PropertyChanged += OnPanePropertyChanged;

        _services.SettingsChanged += OnSettingsChanged;
        _services.OperationQueue.OperationChanged += OnQueueChanged;
        _services.OperationQueue.OperationAdded += OnQueueChanged;

        LeftPaneHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _tab.SetActivePane(0)), true);
        RightPaneHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _tab.SetActivePane(1)), true);
        LeftPaneHost.GotFocus += (_, _) => _tab.SetActivePane(0);
        RightPaneHost.GotFocus += (_, _) => _tab.SetActivePane(1);

        Loaded += OnLoaded;
        UpdateLayoutState();
    }

    public ITabPageHost? Host { get; set; }

    public TabViewModel Tab => _tab;

    public FilePane ActiveFilePane => _tab.ActivePaneIndex == 0 ? _leftPane : _rightPane;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            await _tab.InitializeAsync();
            UpdateLayoutState();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось инициализировать вкладку.", ex);
        }
    }

    // ------------------------------------------------------------------
    // Синхронизация состояния
    // ------------------------------------------------------------------

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.IsDualPane) or nameof(TabViewModel.ActivePaneIndex) or nameof(TabViewModel.PreviewVisible))
        {
            UpdateLayoutState();
        }
    }

    private void OnActivePaneChanged(object? sender, EventArgs e) => UpdateLayoutState();

    private void OnTabSelectionChanged(object? sender, EventArgs e)
    {
        if (_tab.PreviewVisible)
        {
            _preview.Show(_tab.ActivePane.FocusedItem);
        }
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _tab.ActivePane))
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(FilePaneViewModel.Title):
            case nameof(FilePaneViewModel.SearchPlaceholder):
            case nameof(FilePaneViewModel.SearchText):
            case nameof(FilePaneViewModel.IsRecycleBin):
            case nameof(FilePaneViewModel.IsFiltered):
                UpdateSearchBox();
                break;
            case nameof(FilePaneViewModel.StatusText):
                UpdateStatus();
                break;
            case nameof(FilePaneViewModel.CanGoBack):
            case nameof(FilePaneViewModel.CanGoForward):
            case nameof(FilePaneViewModel.CanGoUp):
                UpdateNavigationButtons();
                break;
            case nameof(FilePaneViewModel.FocusedItem):
                if (_tab.PreviewVisible)
                {
                    _preview.Show(_tab.ActivePane.FocusedItem);
                }

                break;
        }
    }

    private void OnSettingsChanged() => UpdateLayoutState();

    private void OnQueueChanged(object? sender, FileOperation operation) => UpdateOperationsText();

    private void UpdateLayoutState()
    {
        if (_disposed)
        {
            return;
        }

        RightPaneHost.Visibility = _tab.IsDualPane ? Visibility.Visible : Visibility.Collapsed;
        Divider.Visibility = _tab.IsDualPane ? Visibility.Visible : Visibility.Collapsed;
        PanesHost.ColumnDefinitions[1].Width = new GridLength(_tab.IsDualPane ? 4 : 0);
        PanesHost.ColumnDefinitions[2].Width = _tab.IsDualPane ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PreviewHost.Visibility = _tab.PreviewVisible ? Visibility.Visible : Visibility.Collapsed;

        if (_tab.PreviewVisible)
        {
            _preview.Show(_tab.ActivePane.FocusedItem);
        }
        else
        {
            _preview.Clear();
        }

        UpdateActivePaneVisuals();
        UpdateSearchBox();
        UpdateStatus();
        UpdateNavigationButtons();
        UpdateOperationsText();
    }

    private void UpdateActivePaneVisuals()
    {
        var accent = ThemeBrushes.Get("AccentFillColorDefaultBrush", Color.FromArgb(255, 0, 120, 212));
        var transparent = new SolidColorBrush(Colors.Transparent);
        LeftPaneHost.BorderBrush = _tab.IsDualPane && _tab.ActivePaneIndex == 0 ? accent : transparent;
        RightPaneHost.BorderBrush = _tab.IsDualPane && _tab.ActivePaneIndex == 1 ? accent : transparent;
    }

    private void UpdateSearchBox()
    {
        _syncingSearch = true;
        try
        {
            var pane = _tab.ActivePane;
            SearchBox.PlaceholderText = pane.SearchPlaceholder;
            if (!string.Equals(SearchBox.Text, pane.SearchText, StringComparison.Ordinal))
            {
                SearchBox.Text = pane.SearchText;
            }
        }
        finally
        {
            _syncingSearch = false;
        }
    }

    private void UpdateStatus() => StatusText.Text = _tab.ActivePane.StatusText;

    private void UpdateNavigationButtons()
    {
        var pane = _tab.ActivePane;
        BackButton.IsEnabled = pane.CanGoBack;
        ForwardButton.IsEnabled = pane.CanGoForward;
        UpButton.IsEnabled = pane.CanGoUp;
    }

    private void UpdateOperationsText()
    {
        var active = _services.OperationQueue.Operations.Count(o => !o.IsFinished);
        OperationsText.Text = active > 0 ? $"Операции ({active})" : "Операции";
    }

    // ------------------------------------------------------------------
    // Навигация и поиск
    // ------------------------------------------------------------------

    private async void OnBackClick(object sender, RoutedEventArgs e) => await _tab.ActivePane.GoBackAsync();

    private async void OnForwardClick(object sender, RoutedEventArgs e) => await _tab.ActivePane.GoForwardAsync();

    private async void OnUpClick(object sender, RoutedEventArgs e) => await _tab.ActivePane.GoUpAsync();

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await _tab.ActivePane.RefreshAsync();

    private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_syncingSearch || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        await _tab.ActivePane.SetSearchTextAsync(sender.Text);
    }

    private async void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        await _tab.ActivePane.RunRecursiveSearchAsync(args.QueryText ?? sender.Text);
    }

    private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _syncingSearch = true;
            SearchBox.Text = string.Empty;
            _syncingSearch = false;
            await _tab.ActivePane.ClearFiltersAsync();
        }
    }

    public void FocusAddress() => _address.FocusAddress();

    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    public void SelectAllInActivePane() => ActiveFilePane.SelectAllItems();

    public async Task OpenHistoryAsync()
    {
        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var dialog = new HistoryDialog(_services, location => _tab.ActivePane.NavigateAsync(location)) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    public async Task OpenSettingsAsync()
    {
        var root = XamlRoot ?? _services.Dialogs.Root;
        if (root == null)
        {
            return;
        }

        var dialog = new SettingsDialog(_services) { XamlRoot = root };
        await dialog.ShowAsync();
    }

    // ------------------------------------------------------------------
    // Командная строка
    // ------------------------------------------------------------------

    private static MenuFlyoutItem CommandItem(string text, string glyph, string? accelerator, bool enabled, Action action)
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

    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        var pane = _tab.ActivePane;
        var flyout = new MenuFlyout();
        flyout.Items.Add(CommandItem("Папка", "\uE8F4", "Ctrl+Shift+N", pane.IsFileSystem, () => _ = pane.NewFolderAsync()));
        flyout.Items.Add(CommandItem("Текстовый документ", "\uE8A5", null, pane.IsFileSystem, () => _ = pane.NewTextDocumentAsync()));
        flyout.ShowAt(NewButton);
    }

    private void OnCutClick(object sender, RoutedEventArgs e) => _tab.ActivePane.CopySelection(true);

    private void OnCopyClick(object sender, RoutedEventArgs e) => _tab.ActivePane.CopySelection(false);

    private void OnPasteClick(object sender, RoutedEventArgs e) => _tab.ActivePane.PasteAsync();

    private void OnRenameClick(object sender, RoutedEventArgs e) => ActiveFilePane.RenameSelected();

    private async void OnShareClick(object sender, RoutedEventArgs e) => await ActiveFilePane.ShareSelectedAsync();

    private async void OnDeleteClick(object sender, RoutedEventArgs e) => await _tab.ActivePane.DeleteSelectionAsync(permanent: false);

    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        var pane = _tab.ActivePane;
        var sort = pane.Sort;
        var flyout = new MenuFlyout();

        void AddField(string text, SortField field)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (sort.Field == field)
            {
                item.Icon = new FontIcon { Glyph = "\uE73E" };
            }

            item.Click += (_, _) => pane.ToggleSort(field);
            flyout.Items.Add(item);
        }

        AddField("Имя", SortField.Name);
        AddField("Дата изменения", SortField.Modified);
        AddField("Тип", SortField.Type);
        AddField("Размер", SortField.Size);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var ascending = new MenuFlyoutItem { Text = "По возрастанию" };
        if (!sort.Descending)
        {
            ascending.Icon = new FontIcon { Glyph = "\uE73E" };
        }

        ascending.Click += (_, _) => SetSortDirection(false);
        flyout.Items.Add(ascending);

        var descending = new MenuFlyoutItem { Text = "По убыванию" };
        if (sort.Descending)
        {
            descending.Icon = new FontIcon { Glyph = "\uE73E" };
        }

        descending.Click += (_, _) => SetSortDirection(true);
        flyout.Items.Add(descending);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var grouping = new MenuFlyoutSubItem { Text = "Группировка" };
        foreach (var (text, field) in new[]
                 {
                     ("Нет", GroupField.None),
                     ("Имя", GroupField.Name),
                     ("Дата изменения", GroupField.Modified),
                     ("Тип", GroupField.Type),
                     ("Размер", GroupField.Size)
                 })
        {
            var item = new MenuFlyoutItem { Text = text };
            if (pane.GroupField == field)
            {
                item.Icon = new FontIcon { Glyph = "\uE73E" };
            }

            item.Click += (_, _) => pane.SetGroup(field);
            grouping.Items.Add(item);
        }

        flyout.Items.Add(grouping);
        flyout.ShowAt(SortButton);
    }

    private void SetSortDirection(bool descending)
    {
        _services.Settings.SortDescending = descending;
        _services.UpdateSettings(_services.Settings);
    }

    private void OnViewClick(object sender, RoutedEventArgs e)
    {
        var pane = _tab.ActivePane;
        var settings = _services.Settings;
        var flyout = new MenuFlyout();

        foreach (var (text, mode) in new[]
                 {
                     ("Таблица", "Details"),
                     ("Список", "List"),
                     ("Крупные значки", "LargeIcons"),
                     ("Плитка", "Tiles")
                 })
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = settings.ViewMode == mode };
            item.Click += (_, _) => pane.SetViewMode(mode);
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var hidden = new ToggleMenuFlyoutItem { Text = "Скрытые элементы", IsChecked = settings.ShowHidden };
        hidden.Click += (_, _) =>
        {
            settings.ShowHidden = hidden.IsChecked;
            _services.UpdateSettings(settings);
        };
        flyout.Items.Add(hidden);

        var extensions = new ToggleMenuFlyoutItem { Text = "Расширения файлов", IsChecked = settings.ShowExtensions };
        extensions.Click += (_, _) =>
        {
            settings.ShowExtensions = extensions.IsChecked;
            _services.UpdateSettings(settings);
        };
        flyout.Items.Add(extensions);

        flyout.ShowAt(ViewButton);
    }

    private void OnFilterClick(object sender, RoutedEventArgs e)
    {
        var pane = _tab.ActivePane;
        var current = pane.Filter;

        var kindBox = new ComboBox
        {
            ItemsSource = new[] { "Все", "Только папки", "Только файлы", "Документы", "Изображения", "Видео", "Аудио", "Архивы", "Другие" },
            SelectedIndex = (int)current.Kind,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var dateBox = new ComboBox
        {
            ItemsSource = new[] { "Любая", "За сегодня", "За последние 7 дней", "За последние 30 дней", "За этот год", "Указать период ниже" },
            SelectedIndex = current.ModifiedAfter.HasValue || current.ModifiedBefore.HasValue ? 5 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var fromPicker = new CalendarDatePicker
        {
            Header = "Изменён не раньше",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Date = current.ModifiedAfter.HasValue ? new DateTimeOffset(current.ModifiedAfter.Value) : null
        };
        var toPicker = new CalendarDatePicker
        {
            Header = "Изменён не позже",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Date = current.ModifiedBefore.HasValue ? new DateTimeOffset(current.ModifiedBefore.Value.Date) : null
        };

        var sizeIndex = 0;
        if (current.MaxSize is 16 * 1024 - 1) sizeIndex = 1;
        else if (current.MinSize == 16 * 1024 && current.MaxSize == 1024 * 1024 - 1) sizeIndex = 2;
        else if (current.MinSize == 1024 * 1024 && current.MaxSize == 128L * 1024 * 1024 - 1) sizeIndex = 3;
        else if (current.MinSize == 128L * 1024 * 1024 && current.MaxSize == 1024L * 1024 * 1024 - 1) sizeIndex = 4;
        else if (current.MinSize == 1024L * 1024 * 1024 && current.MaxSize == null) sizeIndex = 5;

        var sizeBox = new ComboBox
        {
            ItemsSource = new[] { "Любой", "До 16 КБ", "16 КБ – 1 МБ", "1 – 128 МБ", "128 МБ – 1 ГБ", "Больше 1 ГБ" },
            SelectedIndex = sizeIndex,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var panel = new StackPanel { Spacing = 10, Width = 320 };
        panel.Children.Add(new TextBlock { Text = "Тип", FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(kindBox);
        panel.Children.Add(new TextBlock { Text = "Дата изменения", FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(dateBox);
        panel.Children.Add(fromPicker);
        panel.Children.Add(toPicker);
        panel.Children.Add(new TextBlock { Text = "Размер", FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(sizeBox);

        var applyButton = new Button { Content = "Применить" };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) && accentStyle is Style style)
        {
            applyButton.Style = style;
        }

        var resetButton = new Button { Content = "Сбросить" };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(applyButton);
        buttons.Children.Add(resetButton);
        panel.Children.Add(buttons);

        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };

        applyButton.Click += (_, _) =>
        {
            pane.ApplyAdvancedFilter(BuildFilterFromControls(
                kindBox.SelectedIndex,
                dateBox.SelectedIndex,
                fromPicker.Date,
                toPicker.Date,
                sizeBox.SelectedIndex));
            flyout.Hide();
        };

        resetButton.Click += async (_, _) =>
        {
            flyout.Hide();
            _syncingSearch = true;
            SearchBox.Text = string.Empty;
            _syncingSearch = false;
            await pane.ClearFiltersAsync();
        };

        flyout.ShowAt(FilterButton);
    }

    private static FileFilter BuildFilterFromControls(int kindIndex, int dateIndex, DateTimeOffset? from, DateTimeOffset? to, int sizeIndex)
    {
        var filter = new FileFilter { Kind = (FileKindFilter)Math.Clamp(kindIndex, 0, 8) };
        var today = DateTime.Today;

        DateTime? after = dateIndex switch
        {
            1 => today,
            2 => today.AddDays(-6),
            3 => today.AddDays(-29),
            4 => new DateTime(today.Year, 1, 1),
            _ => null
        };
        DateTime? before = null;

        if (dateIndex is 0 or 5)
        {
            if (from.HasValue)
            {
                after = from.Value.LocalDateTime.Date;
            }

            if (to.HasValue)
            {
                before = to.Value.LocalDateTime.Date.AddDays(1).AddTicks(-1);
            }
        }

        filter = filter with { ModifiedAfter = after, ModifiedBefore = before };

        (long? Min, long? Max) sizeRange = sizeIndex switch
        {
            1 => (null, 16L * 1024 - 1),
            2 => (16L * 1024, 1024L * 1024 - 1),
            3 => (1024L * 1024, 128L * 1024 * 1024 - 1),
            4 => (128L * 1024 * 1024, 1024L * 1024 * 1024 - 1),
            5 => (1024L * 1024 * 1024, null),
            _ => (null, null)
        };

        return filter with { MinSize = sizeRange.Min, MaxSize = sizeRange.Max };
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var pane = _tab.ActivePane;
        var flyout = new MenuFlyout();

        flyout.Items.Add(CommandItem("Новая вкладка", "\uE8A7", "Ctrl+T", true, () => Host?.NewTab()));
        flyout.Items.Add(CommandItem("Дублировать вкладку", "\uE8C8", null, true, () => Host?.DuplicateTab(this)));
        flyout.Items.Add(CommandItem("Закрыть вкладку", "\uE711", "Ctrl+W", true, () => Host?.CloseTab(this)));
        flyout.Items.Add(new MenuFlyoutSeparator());

        var dual = new ToggleMenuFlyoutItem { Text = "Две панели", IsChecked = _tab.IsDualPane };
        dual.Click += (_, _) => _tab.ToggleDualPane();
        flyout.Items.Add(dual);

        var preview = new ToggleMenuFlyoutItem { Text = "Область предпросмотра", IsChecked = _tab.PreviewVisible };
        preview.Click += (_, _) => _tab.PreviewVisible = !_tab.PreviewVisible;
        flyout.Items.Add(preview);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var terminalPath = pane.IsFileSystem ? pane.Location.Path : _services.KnownFolders.ProfilePath;
        flyout.Items.Add(CommandItem("Открыть терминал", "\uE756", "Ctrl+Alt+T", true, () => _ = _services.Launcher.OpenTerminalAsync(terminalPath)));

        var otherFolder = _tab.IsDualPane && _tab.OtherPane.IsFileSystem ? _tab.OtherPane.Location.Path : string.Empty;
        flyout.Items.Add(CommandItem("Сравнить папки…", "\uE8AB", null, pane.IsFileSystem, () => _ = ActiveFilePane.CompareFoldersAsync(otherFolder)));
        flyout.Items.Add(CommandItem("История и закладки", "\uE81C", "Ctrl+H", true, () => _ = OpenHistoryAsync()));
        flyout.Items.Add(CommandItem("Настройки", "\uE713", null, true, () => _ = OpenSettingsAsync()));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(CommandItem("Открыть новое окно", "\uE8A7", null, true, () => _services.Launcher.OpenNewWindow(pane.IsFileSystem ? pane.Location.Path : null)));
        flyout.Items.Add(CommandItem("Перезапустить от имени администратора", "\uE7EF", null, !_services.Launcher.IsElevated, () => Host?.RestartElevated(pane.IsFileSystem ? pane.Location.Path : null)));

        flyout.ShowAt(MoreButton);
    }

    private void OnViewDetailsClick(object sender, RoutedEventArgs e) => _tab.ActivePane.SetViewMode("Details");

    private void OnViewLargeIconsClick(object sender, RoutedEventArgs e) => _tab.ActivePane.SetViewMode("LargeIcons");

    // ------------------------------------------------------------------
    // Очередь операций
    // ------------------------------------------------------------------

    private void OnOperationsClick(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Spacing = 12, Width = 480 };
        var operations = _services.OperationQueue.Operations.Reverse().ToList();
        var subscriptions = new List<(FileOperation Operation, PropertyChangedEventHandler Handler)>();

        if (operations.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Очередь операций пуста. Здесь появятся копирование, перемещение, удаление и переименование с прогрессом, паузой и отменой.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8
            });
        }

        foreach (var operation in operations)
        {
            var (row, handler) = BuildOperationRow(operation);
            panel.Children.Add(row);
            subscriptions.Add((operation, handler));
        }

        var clearButton = new Button { Content = "Очистить завершённые", IsEnabled = operations.Any(o => o.IsFinished) };
        clearButton.Click += (_, _) =>
        {
            _services.OperationQueue.ClearFinished();
            _operationsFlyout?.Hide();
        };

        var cancelAllButton = new Button { Content = "Отменить все активные", IsEnabled = operations.Any(o => !o.IsFinished) };
        cancelAllButton.Click += (_, _) => _services.OperationQueue.CancelAll();

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        footer.Children.Add(clearButton);
        footer.Children.Add(cancelAllButton);
        panel.Children.Add(footer);

        var flyout = new Flyout
        {
            Content = new ScrollViewer { Content = panel, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Placement = FlyoutPlacementMode.TopEdgeAlignedRight
        };

        flyout.Closed += (_, _) =>
        {
            foreach (var (operation, handler) in subscriptions)
            {
                operation.PropertyChanged -= handler;
            }

            _operationsFlyout = null;
        };

        _operationsFlyout = flyout;
        flyout.ShowAt(OperationsButton);
    }

    private (FrameworkElement Row, PropertyChangedEventHandler Handler) BuildOperationRow(FileOperation operation)
    {
        var title = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { FontSize = 12, Opacity = 0.85 };
        var currentItem = new TextBlock { FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
        var progress = new ProgressBar { Minimum = 0, Maximum = 100 };
        var errors = new TextBlock { FontSize = 11, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        var pauseButton = new Button { Content = "Пауза", MinWidth = 96 };
        var cancelButton = new Button { Content = "Отменить", MinWidth = 86 };

        pauseButton.Click += (_, _) =>
        {
            if (operation.State == FileOperationState.Paused)
            {
                _services.OperationQueue.Resume(operation.Id);
            }
            else
            {
                _services.OperationQueue.Pause(operation.Id);
            }
        };

        cancelButton.Click += (_, _) => _services.OperationQueue.Cancel(operation.Id);

        void Refresh()
        {
            title.Text = operation.Title;
            status.Text = operation.StatusText + (string.IsNullOrEmpty(operation.ProgressText) ? string.Empty : $"   {operation.ProgressText}");
            currentItem.Text = operation.CurrentItem ?? string.Empty;
            currentItem.Visibility = string.IsNullOrEmpty(operation.CurrentItem) ? Visibility.Collapsed : Visibility.Visible;
            progress.IsIndeterminate = operation.State == FileOperationState.Pending;
            progress.Value = operation.Progress * 100.0;

            var errorText = operation.ErrorMessage;
            if (string.IsNullOrEmpty(errorText) && operation.Errors.Count > 0)
            {
                errorText = string.Join("\n", operation.Errors.Take(3).Select(e => "• " + e.Message));
                if (operation.Errors.Count > 3)
                {
                    errorText += $"\n… и ещё {operation.Errors.Count - 3}";
                }
            }

            errors.Text = errorText ?? string.Empty;
            errors.Visibility = string.IsNullOrEmpty(errorText) ? Visibility.Collapsed : Visibility.Visible;
            pauseButton.Content = operation.IsPaused ? "Продолжить" : "Пауза";
            pauseButton.IsEnabled = operation.CanPause;
            cancelButton.IsEnabled = operation.CanCancel;
        }

        PropertyChangedEventHandler handler = (_, _) => Refresh();
        operation.PropertyChanged += handler;
        Refresh();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(pauseButton);
        buttons.Children.Add(cancelButton);

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(title);
        stack.Children.Add(status);
        stack.Children.Add(currentItem);
        stack.Children.Add(progress);
        stack.Children.Add(errors);
        stack.Children.Add(buttons);

        var border = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(6),
            Background = ThemeBrushes.Get("SubtleFillColorSecondaryBrush", Color.FromArgb(24, 128, 128, 128)),
            Child = stack
        };

        return (border, handler);
    }

    // ------------------------------------------------------------------
    // Освобождение ресурсов
    // ------------------------------------------------------------------

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _operationsFlyout?.Hide();
        _tab.PropertyChanged -= OnTabPropertyChanged;
        _tab.ActivePaneChanged -= OnActivePaneChanged;
        _tab.SelectionChanged -= OnTabSelectionChanged;
        _tab.Left.PropertyChanged -= OnPanePropertyChanged;
        _tab.Right.PropertyChanged -= OnPanePropertyChanged;
        _services.SettingsChanged -= OnSettingsChanged;
        _services.OperationQueue.OperationChanged -= OnQueueChanged;
        _services.OperationQueue.OperationAdded -= OnQueueChanged;
        _tab.Dispose();
    }
}
