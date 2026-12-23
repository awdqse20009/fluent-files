using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Filtering;
using FluentFiles.Core.Models;
using FluentFiles.Core.Navigation;
using FluentFiles.Core.Operations;
using FluentFiles.Core.Services;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FluentFiles.App.ViewModels;

/// <summary>
/// Состояние одной файловой панели: навигация, загрузка, фильтрация, сортировка, группировка,
/// выделение, поиск и команды изменения содержимого. UI общается с ней через свойства и события.
/// </summary>
public sealed class FilePaneViewModel : ObservableObject, IDisposable
{
    private const int SearchResultLimit = 5000;
    private const int GalleryLimit = 2000;

    private readonly AppServices _services;
    private readonly UiDispatcher _ui;
    private readonly NavigationHistory<Location> _history = new();

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;
    private List<FileEntry> _folderEntries = new();
    private List<FileEntry> _rawEntries = new();
    private List<FileItemViewModel> _specialItems = new();
    private List<FileItemViewModel> _visibleItems = new();
    private List<FileGroupViewModel> _groups = new();
    private List<FileItemViewModel> _selected = new();
    private FileItemViewModel? _focused;
    private FileFilter _advancedFilter = new();
    private string _searchText = string.Empty;
    private bool _isLoading;
    private bool _isSearching;
    private string? _errorMessage;
    private bool _isSearchResults;
    private string _statusText = string.Empty;
    private string? _pendingSelectPath;
    private bool _pendingRename;
    private bool _disposed;

    public FilePaneViewModel(AppServices services, string id)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _ui = services.Ui;
        Id = id;
        _history.Changed += (_, _) => RaiseNavigationState();
        _services.SettingsChanged += OnSettingsChanged;
        _services.PinnedFoldersChanged += OnPinnedFoldersChanged;
        _services.OperationQueue.OperationChanged += OnOperationChanged;
    }

    public string Id { get; }

    public event EventHandler? LocationChanged;

    public event EventHandler? SelectionChanged;

    public event EventHandler? ViewRebuilt;

    // ------------------------------------------------------------------
    // Состояние расположения
    // ------------------------------------------------------------------

    public Location Location => _history.Current ?? Location.Home;

    public bool IsFileSystem => Location.IsFileSystem;

    public bool IsHome => Location.Kind == LocationKind.Home;

    public bool IsThisPc => Location.Kind == LocationKind.ThisPc;

    public bool IsGallery => Location.Kind == LocationKind.Gallery;

    public bool IsRecycleBin => Location.Kind == LocationKind.RecycleBin;

    public bool IsNetwork => Location.Kind == LocationKind.Network;

    public bool IsVirtual => !Location.IsFileSystem;

    public bool CanRename => IsFileSystem || IsGallery;

    public bool CanCreateItems => IsFileSystem;

    public string Title => Location.IsFileSystem ? PathUtil.GetDisplayName(Location.Path) : Location.DisplayName;

    public string IconGlyph => Location.Kind switch
    {
        LocationKind.Home => "\uE80F",
        LocationKind.Gallery => "\uE91B",
        LocationKind.ThisPc => "\uE977",
        LocationKind.RecycleBin => "\uE74D",
        LocationKind.Network => "\uE968",
        _ => "\uE8B7"
    };

    public string AddressText => Location.IsFileSystem ? Location.Path : Location.DisplayName;

    public string SearchPlaceholder => $"Поиск: {Title}";

    public bool CanGoBack => _history.CanGoBack;

    public bool CanGoForward => _history.CanGoForward;

    public bool CanGoUp => Location.IsFileSystem && PathUtil.GetParent(Location.Path) != null;

    public IReadOnlyList<FileItemViewModel> VisibleItems => _visibleItems;

    public IReadOnlyList<FileGroupViewModel> Groups => _groups;

    public IReadOnlyList<FileItemViewModel> SelectedItems => _selected;

    public FileItemViewModel? FocusedItem => _focused;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsSearching
    {
        get => _isSearching;
        private set => SetProperty(ref _isSearching, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool IsSearchResults => _isSearchResults;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string SearchText => _searchText;

    public FileFilter Filter => _advancedFilter with { SearchText = _searchText, ShowHidden = _services.Settings.ShowHidden };

    public bool IsFiltered => Filter.IsActive;

    public SortDescription Sort => _services.Settings.ToSortDescription();

    public GroupField GroupField => _services.Settings.ToGroupField();

    public bool UseGrouping => GroupField != GroupField.None
        && EffectiveViewMode is "Details" or "List"
        && (Location.IsFileSystem || Location.Kind == LocationKind.Gallery);

    /// <summary>Виртуальные представления «Главная» и «Галерея» используют плитку/крупные значки, как в Проводнике.</summary>
    public string EffectiveViewMode => Location.Kind switch
    {
        LocationKind.Home => "Tiles",
        LocationKind.Gallery => "LargeIcons",
        _ => _services.Settings.ViewMode
    };

    public bool UseLargeIcons => EffectiveViewMode is "LargeIcons" or "Tiles";

    public bool IsRecycleEmpty => IsRecycleBin && _visibleItems.Count == 0 && !IsLoading && !HasError;

    // ------------------------------------------------------------------
    // Навигация
    // ------------------------------------------------------------------

    public async Task InitializeAsync(Location location)
    {
        _history.Reset(location);
        await LoadAsync().ConfigureAwait(true);
    }

    public async Task NavigateAsync(Location location, bool addHistory = true)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (location.IsFileSystem)
        {
            if (!PathUtil.TryNormalize(location.Path, out var normalized))
            {
                ShowError("Недопустимый путь.");
                return;
            }

            location = Location.FromPath(normalized);
        }

        if (addHistory && _history.Current is not null && EqualityComparer<Location>.Default.Equals(Location, location))
        {
            await RefreshAsync().ConfigureAwait(true);
            return;
        }

        if (addHistory)
        {
            _history.Navigate(location);
            _services.AddRecentLocation(location);
        }
        else
        {
            _history.Reset(location);
        }

        await LoadAsync().ConfigureAwait(true);
    }

    public async Task GoBackAsync()
    {
        if (_history.GoBack())
        {
            _services.AddRecentLocation(Location);
            await LoadAsync().ConfigureAwait(true);
        }
    }

    public async Task GoForwardAsync()
    {
        if (_history.GoForward())
        {
            _services.AddRecentLocation(Location);
            await LoadAsync().ConfigureAwait(true);
        }
    }

    public async Task GoUpAsync()
    {
        if (!Location.IsFileSystem)
        {
            return;
        }

        var parent = PathUtil.GetParent(Location.Path);
        if (parent != null)
        {
            await NavigateAsync(Location.FromPath(parent)).ConfigureAwait(true);
        }
    }

    public async Task RefreshAsync()
    {
        if (_isSearchResults && !string.IsNullOrWhiteSpace(_searchText))
        {
            await RunRecursiveSearchAsync(_searchText).ConfigureAwait(true);
        }
        else
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        _searchCts?.Cancel();
        _isSearchResults = false;
        OnPropertyChanged(nameof(IsSearchResults));

        if (_searchText.Length > 0)
        {
            _searchText = string.Empty;
            OnPropertyChanged(nameof(SearchText));
        }

        _advancedFilter = new FileFilter();
        ErrorMessage = null;
        IsLoading = true;
        StatusText = "Загрузка…";

        var location = Location;

        try
        {
            var entries = new List<FileEntry>();
            var special = new List<FileItemViewModel>();

            switch (location.Kind)
            {
                case LocationKind.Home:
                    special = BuildHomeItems();
                    break;
                case LocationKind.ThisPc:
                    special = BuildDriveItems();
                    break;
                case LocationKind.Gallery:
                    entries = await LoadGalleryAsync(ct).ConfigureAwait(true);
                    break;
                case LocationKind.RecycleBin:
                    special = await BuildRecycleItemsAsync(ct).ConfigureAwait(true);
                    break;
                case LocationKind.Network:
                    special = await BuildNetworkItemsAsync(ct).ConfigureAwait(true);
                    break;
                default:
                    if (!_services.FileSystem.DirectoryExists(location.Path))
                    {
                        throw new FileSystemException(FileSystemErrorKind.NotFound, location.Path);
                    }

                    entries = (await _services.FileSystem.ListAsync(location.Path, ct).ConfigureAwait(true)).ToList();
                    break;
            }

            if (_loadCts != cts || ct.IsCancellationRequested)
            {
                return;
            }

            _folderEntries = entries;
            _rawEntries = entries;
            _specialItems = special;
            IsLoading = false;
            RebuildView();
            RaiseNavigationState();
        }
        catch (OperationCanceledException)
        {
            // Навигация уже переключилась на другое расположение.
        }
        catch (Exception ex)
        {
            if (_loadCts != cts)
            {
                return;
            }

            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, location.Path);
            _services.Logger.Warn($"Не удалось открыть «{location.Serialize()}»: {mapped.UserMessage}", ex);

            _folderEntries = new List<FileEntry>();
            _rawEntries = new List<FileEntry>();
            _specialItems = new List<FileItemViewModel>();
            _visibleItems = new List<FileItemViewModel>();
            _groups = new List<FileGroupViewModel>();
            _selected = new List<FileItemViewModel>();
            _focused = null;
            IsLoading = false;

            OnPropertyChanged(nameof(VisibleItems));
            OnPropertyChanged(nameof(Groups));
            OnPropertyChanged(nameof(IsRecycleEmpty));
            OnPropertyChanged(nameof(IsFiltered));
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            ErrorMessage = mapped.UserMessage;
            StatusText = "Ошибка";
            ViewRebuilt?.Invoke(this, EventArgs.Empty);
            RaiseNavigationState();
        }
    }

    private List<FileItemViewModel> BuildHomeItems()
    {
        var items = new List<FileItemViewModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string path, string? displayName)
        {
            if (string.IsNullOrWhiteSpace(path) || !PathUtil.TryNormalize(path, out var normalized) || !seen.Add(normalized))
            {
                return;
            }

            if (!_services.FileSystem.DirectoryExists(normalized))
            {
                return;
            }

            var existing = _services.FileSystem.GetEntry(normalized);
            var name = string.IsNullOrWhiteSpace(displayName) ? PathUtil.GetDisplayName(normalized) : displayName!;
            var entry = existing != null
                ? existing with { Name = name }
                : new FileEntry { FullPath = normalized, Name = name, IsDirectory = true, Attributes = FileAttributesFlags.Directory };

            items.Add(new FileItemViewModel(entry, showExtensions: _services.Settings.ShowExtensions));
        }

        foreach (var pinned in _services.Settings.PinnedFolders)
        {
            Add(pinned, null);
        }

        foreach (var (_, name, path) in _services.KnownFolders.QuickFolders)
        {
            Add(path, name);
        }

        return items;
    }

    private List<FileItemViewModel> BuildDriveItems()
    {
        var items = new List<FileItemViewModel>();
        foreach (var drive in _services.FileSystem.GetDrives())
        {
            var entry = new FileEntry
            {
                FullPath = drive.RootPath,
                Name = drive.DisplayName,
                IsDirectory = true,
                Modified = DateTime.MinValue,
                Attributes = FileAttributesFlags.Directory
            };
            items.Add(new FileItemViewModel(entry, drive: drive, showExtensions: _services.Settings.ShowExtensions));
        }

        return items;
    }

    private async Task<List<FileItemViewModel>> BuildRecycleItemsAsync(CancellationToken cancellationToken)
    {
        var recycleItems = await _services.RecycleBin.ListAsync(cancellationToken).ConfigureAwait(true);
        var result = new List<FileItemViewModel>(recycleItems.Count);

        foreach (var item in recycleItems)
        {
            var original = string.IsNullOrWhiteSpace(item.OriginalPath) ? item.ActualPath : item.OriginalPath;
            var entry = new FileEntry
            {
                FullPath = original,
                Name = item.Name,
                IsDirectory = item.IsFolder,
                Size = item.IsFolder ? 0 : item.Size,
                Modified = item.DateDeleted ?? DateTime.MinValue,
                Attributes = item.IsFolder ? FileAttributesFlags.Directory : FileAttributesFlags.None
            };
            result.Add(new FileItemViewModel(entry, recycleItem: item, showExtensions: _services.Settings.ShowExtensions));
        }

        return result;
    }

    private async Task<List<FileItemViewModel>> BuildNetworkItemsAsync(CancellationToken cancellationToken)
    {
        var computers = await _services.Launcher.GetNetworkComputersAsync(cancellationToken).ConfigureAwait(true);
        var result = new List<FileItemViewModel>(computers.Count);

        foreach (var remote in computers)
        {
            var entry = new FileEntry
            {
                FullPath = remote,
                Name = remote.TrimStart('\\'),
                IsDirectory = true,
                Modified = DateTime.MinValue,
                Attributes = FileAttributesFlags.Directory
            };
            result.Add(new FileItemViewModel(entry, showExtensions: _services.Settings.ShowExtensions));
        }

        return result;
    }

    private async Task<List<FileEntry>> LoadGalleryAsync(CancellationToken cancellationToken)
    {
        var result = new List<FileEntry>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        var pictures = _services.KnownFolders.PicturesPath;
        if (Directory.Exists(pictures))
        {
            queue.Enqueue(pictures);
        }

        var cameraRoll = Path.Combine(pictures, "Camera Roll");
        if (Directory.Exists(cameraRoll))
        {
            queue.Enqueue(cameraRoll);
        }

        var directoriesVisited = 0;
        while (queue.Count > 0 && result.Count < GalleryLimit && directoriesVisited < 400)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = queue.Dequeue();
            if (!visited.Add(directory))
            {
                continue;
            }

            directoriesVisited++;
            IReadOnlyList<FileEntry> children;
            try
            {
                children = await _services.FileSystem.ListAsync(directory, cancellationToken).ConfigureAwait(true);
            }
            catch (FileSystemException)
            {
                continue;
            }

            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (child.IsDirectory)
                {
                    if (!child.IsHidden && (child.Attributes & FileAttributesFlags.ReparsePoint) == 0)
                    {
                        queue.Enqueue(child.FullPath);
                    }
                }
                else if (FileFilterEngine.IsImage(child.Extension))
                {
                    result.Add(child);
                    if (result.Count >= GalleryLimit)
                    {
                        break;
                    }
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------
    // Построение представления: фильтр → сортировка → группировка
    // ------------------------------------------------------------------

    private void RebuildView()
    {
        var settings = _services.Settings;
        var filter = Filter;
        var sort = Sort;
        var kind = Location.Kind;
        List<FileItemViewModel> items;

        if (kind is LocationKind.Home or LocationKind.ThisPc or LocationKind.RecycleBin or LocationKind.Network)
        {
            var matching = _specialItems.Where(vm => FileFilterEngine.Matches(vm.Entry, filter)).ToList();

            if (kind == LocationKind.Home)
            {
                items = matching;
            }
            else
            {
                var byEntry = new Dictionary<FileEntry, FileItemViewModel>(ReferenceEqualityComparer.Instance);
                foreach (var vm in matching)
                {
                    byEntry[vm.Entry] = vm;
                }

                items = FileSorter.Sort(matching.Select(vm => vm.Entry), sort).Select(e => byEntry[e]).ToList();
            }

            foreach (var vm in items)
            {
                vm.SetShowExtensions(settings.ShowExtensions);
            }
        }
        else
        {
            var filtered = FileFilterEngine.Apply(_rawEntries, filter);
            var sorted = FileSorter.Sort(filtered, sort);
            items = sorted.Select(e => new FileItemViewModel(e, showExtensions: settings.ShowExtensions)).ToList();
        }

        _visibleItems = items;

        var groupField = UseGrouping ? GroupField : GroupField.None;
        if (groupField != GroupField.None)
        {
            var byEntry = new Dictionary<FileEntry, FileItemViewModel>(ReferenceEqualityComparer.Instance);
            foreach (var vm in items)
            {
                byEntry[vm.Entry] = vm;
            }

            var groups = FileGrouper.Group(items.Select(vm => vm.Entry), groupField, DateTime.Now);
            _groups = groups.Select(g => new FileGroupViewModel(g.Title, g.Items.Select(e => byEntry[e]))).ToList();
        }
        else
        {
            _groups = new List<FileGroupViewModel>();
        }

        _selected = new List<FileItemViewModel>();
        _focused = null;

        OnPropertyChanged(nameof(VisibleItems));
        OnPropertyChanged(nameof(Groups));
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(IsRecycleEmpty));
        OnPropertyChanged(nameof(UseGrouping));
        OnPropertyChanged(nameof(GroupField));
        OnPropertyChanged(nameof(EffectiveViewMode));
        OnPropertyChanged(nameof(UseLargeIcons));
        OnPropertyChanged(nameof(Sort));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        UpdateStatus();
        ViewRebuilt?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateStatus()
    {
        if (IsLoading)
        {
            return;
        }

        if (HasError)
        {
            StatusText = "Ошибка";
            return;
        }

        var parts = new List<string>();
        parts.Add(_isSearchResults
            ? $"Результаты поиска: {Formatting.FormatItems(_visibleItems.Count)}"
            : Formatting.FormatItems(_visibleItems.Count));

        if (_selected.Count > 0)
        {
            var bytes = _selected.Where(vm => !vm.IsDirectory).Sum(vm => vm.Entry.Size);
            var selectedText = $"Выбрано: {Formatting.FormatItems(_selected.Count)}";
            if (bytes > 0)
            {
                selectedText += "  " + Formatting.FormatSize(bytes);
            }

            parts.Add(selectedText);
        }

        StatusText = string.Join("   |   ", parts);
    }

    private void RaiseNavigationState()
    {
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(IsFileSystem));
        OnPropertyChanged(nameof(IsHome));
        OnPropertyChanged(nameof(IsThisPc));
        OnPropertyChanged(nameof(IsGallery));
        OnPropertyChanged(nameof(IsRecycleBin));
        OnPropertyChanged(nameof(IsNetwork));
        OnPropertyChanged(nameof(IsVirtual));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IconGlyph));
        OnPropertyChanged(nameof(AddressText));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(CanCreateItems));
        OnPropertyChanged(nameof(UseGrouping));
        OnPropertyChanged(nameof(EffectiveViewMode));
        OnPropertyChanged(nameof(UseLargeIcons));
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(IsRecycleEmpty));
        LocationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsChanged()
    {
        if (_disposed)
        {
            return;
        }

        _ui.Post(() =>
        {
            if (_disposed || IsLoading)
            {
                return;
            }

            RebuildView();
            RaiseNavigationState();
        });
    }

    private void OnPinnedFoldersChanged()
    {
        if (_disposed || !IsHome)
        {
            return;
        }

        _ui.Post(() =>
        {
            if (!_disposed && IsHome)
            {
                _ = RefreshAsync();
            }
        });
    }

    // ------------------------------------------------------------------
    // Сортировка, группировка, вид, фильтры
    // ------------------------------------------------------------------

    public void ToggleSort(SortField field)
    {
        var current = Sort;
        var descending = current.Field == field && !current.Descending;
        _services.Settings.SortField = field.ToString();
        _services.Settings.SortDescending = descending;
        _services.UpdateSettings(_services.Settings);
    }

    public void SetGroup(GroupField field)
    {
        _services.Settings.GroupField = field.ToString();
        _services.UpdateSettings(_services.Settings);
    }

    public void SetViewMode(string mode)
    {
        if (_services.Settings.ViewMode == mode)
        {
            return;
        }

        _services.Settings.ViewMode = mode;
        _services.UpdateSettings(_services.Settings);
    }

    public async Task SetSearchTextAsync(string? text)
    {
        var value = text ?? string.Empty;
        if (string.Equals(_searchText, value, StringComparison.Ordinal))
        {
            return;
        }

        _searchText = value;
        OnPropertyChanged(nameof(SearchText));

        if (_isSearchResults && value.Length == 0)
        {
            await LoadAsync().ConfigureAwait(true);
            return;
        }

        if (!IsLoading)
        {
            RebuildView();
            OnPropertyChanged(nameof(IsFiltered));
        }
    }

    /// <summary>Рекурсивный поиск по текущей папке (Enter в поле поиска).</summary>
    public async Task RunRecursiveSearchAsync(string? query = null)
    {
        var text = (query ?? _searchText ?? string.Empty).Trim();
        _searchText = text;
        OnPropertyChanged(nameof(SearchText));

        if (text.Length == 0)
        {
            if (_isSearchResults)
            {
                await LoadAsync().ConfigureAwait(true);
            }
            else
            {
                RebuildView();
            }

            return;
        }

        if (!Location.IsFileSystem)
        {
            if (!IsLoading)
            {
                RebuildView();
            }

            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;

        _loadCts?.Cancel();
        IsLoading = false;
        ErrorMessage = null;
        IsSearching = true;
        StatusText = "Поиск…";

        var root = Location.Path;
        var filter = Filter with { SearchText = text };
        var results = new List<FileEntry>();
        var queue = new Queue<string>();
        queue.Enqueue(root);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoriesScanned = 0;

        try
        {
            while (queue.Count > 0 && results.Count < SearchResultLimit)
            {
                ct.ThrowIfCancellationRequested();
                var directory = queue.Dequeue();
                if (!visited.Add(directory))
                {
                    continue;
                }

                directoriesScanned++;
                IReadOnlyList<FileEntry> children;
                try
                {
                    children = await _services.FileSystem.ListAsync(directory, ct).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (FileSystemException)
                {
                    continue;
                }

                foreach (var child in children)
                {
                    ct.ThrowIfCancellationRequested();
                    if (child.IsDirectory)
                    {
                        if (!child.IsHidden && (child.Attributes & FileAttributesFlags.ReparsePoint) == 0)
                        {
                            queue.Enqueue(child.FullPath);
                        }
                    }

                    if (FileFilterEngine.Matches(child, filter))
                    {
                        results.Add(child);
                        if (results.Count >= SearchResultLimit)
                        {
                            break;
                        }
                    }
                }

                if (directoriesScanned % 8 == 0)
                {
                    StatusText = $"Поиск… найдено: {results.Count}";
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (_searchCts != cts)
            {
                return;
            }

            var mapped = FileErrorMapper.Map(ex, root);
            _services.Logger.Warn("Ошибка поиска.", ex);
            ErrorMessage = mapped.UserMessage;
        }
        finally
        {
            if (_searchCts == cts)
            {
                IsSearching = false;
            }
        }

        if (_searchCts != cts || ct.IsCancellationRequested)
        {
            return;
        }

        _rawEntries = results;
        _isSearchResults = true;
        OnPropertyChanged(nameof(IsSearchResults));
        RebuildView();
        RaiseNavigationState();
    }

    public void ApplyAdvancedFilter(FileFilter filter)
    {
        _advancedFilter = filter with { SearchText = string.Empty, ShowHidden = false };
        RebuildView();
        OnPropertyChanged(nameof(IsFiltered));
    }

    public async Task ClearFiltersAsync()
    {
        _advancedFilter = new FileFilter();
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));

        if (_isSearchResults)
        {
            await LoadAsync().ConfigureAwait(true);
        }
        else
        {
            RebuildView();
            OnPropertyChanged(nameof(IsFiltered));
        }
    }

    // ------------------------------------------------------------------
    // Выделение и значки
    // ------------------------------------------------------------------

    public void SetSelection(IEnumerable<FileItemViewModel> selected, FileItemViewModel? focused)
    {
        _selected = selected.ToList();
        _focused = focused ?? _selected.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(FocusedItem));
        UpdateStatus();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RequestIconAsync(FileItemViewModel item)
    {
        if (item.Icon != null || item.IconRequested)
        {
            return;
        }

        item.MarkIconRequested();
        var large = UseLargeIcons;
        var drive = item.Drive;
        var entry = item.Entry;

        var png = await Task.Run(() => drive != null
            ? _services.Icons.GetDriveIconPng(drive.RootPath, large)
            : _services.Icons.GetIconPng(entry, large)).ConfigureAwait(false);

        if (png == null || _disposed)
        {
            return;
        }

        await _ui.EnqueueAsync(() => { _ = SetIconOnUiAsync(item, png); }).ConfigureAwait(false);
    }

    private async Task SetIconOnUiAsync(FileItemViewModel item, byte[] png)
    {
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(png))
            {
                await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            }

            await _ui.EnqueueAsync(() => item.SetIcon(bitmap)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Не удалось создать изображение значка.", ex);
        }
    }

    // ------------------------------------------------------------------
    // Команды над элементами
    // ------------------------------------------------------------------

    public void ShowError(string message)
    {
        ErrorMessage = message;
        _services.Logger.Warn(message);
    }

    public void DismissError() => ErrorMessage = null;

    public async Task OpenItemAsync(FileItemViewModel? item)
    {
        if (item == null)
        {
            return;
        }

        try
        {
            if (item.RecycleItem is { } recycleItem)
            {
                await RestoreRecycleItemAsync(item).ConfigureAwait(true);
                return;
            }

            if (item.Drive is { } drive)
            {
                await NavigateAsync(Location.FromPath(drive.RootPath)).ConfigureAwait(true);
                return;
            }

            if (IsHome)
            {
                await NavigateAsync(Location.FromPath(item.FullPath)).ConfigureAwait(true);
                return;
            }

            if (IsNetwork)
            {
                await NavigateAsync(Location.FromPath(item.FullPath)).ConfigureAwait(true);
                return;
            }

            if (item.IsDirectory)
            {
                await NavigateAsync(Location.FromPath(item.FullPath)).ConfigureAwait(true);
                return;
            }

            // Ярлык на папку открываем внутри приложения.
            if (string.Equals(item.Entry.Extension, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var target = TryResolveShortcutTarget(item.FullPath);
                if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
                {
                    await NavigateAsync(Location.FromPath(target!)).ConfigureAwait(true);
                    return;
                }
            }

            await _services.Launcher.OpenAsync(item.FullPath).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, item.FullPath);
            _services.Logger.Warn($"Не удалось открыть «{item.FullPath}».", ex);
            ShowError(mapped.UserMessage);
        }
    }

    private static string? TryResolveShortcutTarget(string shortcutPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null)
            {
                return null;
            }

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            return (string?)shortcut.TargetPath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void CopySelection(bool cut)
    {
        if (!IsFileSystem && !IsGallery)
        {
            return;
        }

        var paths = _selected.Select(vm => vm.FullPath).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            _services.Clipboard.SetFiles(paths, cut);
        }
        catch (Exception ex)
        {
            ShowError(FileErrorMapper.Map(ex).UserMessage);
        }
    }

    public void CopyPathToClipboard()
    {
        var text = _selected.Count > 0
            ? string.Join(Environment.NewLine, _selected.Select(vm => vm.FullPath))
            : AddressText;
        try
        {
            _services.Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            ShowError(FileErrorMapper.Map(ex).UserMessage);
        }
    }

    public bool CanPaste()
    {
        if (!IsFileSystem)
        {
            return false;
        }

        var content = _services.Clipboard.GetContent();
        return content is { HasFiles: true };
    }

    public void PasteAsync()
    {
        if (!IsFileSystem)
        {
            return;
        }

        var content = _services.Clipboard.GetContent();
        if (content is not { HasFiles: true })
        {
            return;
        }

        var sources = content.Paths.Where(p => _services.FileSystem.FileExists(p) || _services.FileSystem.DirectoryExists(p)).ToList();
        if (sources.Count == 0)
        {
            ShowError("Элементы в буфере обмена больше не существуют. Возможно, они были перемещены или удалены.");
            return;
        }

        var request = content.IsCut
            ? FileOperationRequest.Move(sources, Location.Path)
            : FileOperationRequest.Copy(sources, Location.Path);

        var operation = _services.OperationQueue.Enqueue(request);

        if (content.IsCut)
        {
            void OnFinished(object? sender, FileOperation finished)
            {
                if (finished.Id != operation.Id || !finished.IsFinished)
                {
                    return;
                }

                _services.OperationQueue.OperationChanged -= OnFinished;
                if (finished.State is FileOperationState.Completed or FileOperationState.CompletedWithErrors)
                {
                    _services.Clipboard.Clear();
                }
            }

            _services.OperationQueue.OperationChanged += OnFinished;
        }
    }

    public async Task DeleteSelectionAsync(bool permanent)
    {
        if (_selected.Count == 0)
        {
            return;
        }

        if (IsRecycleBin)
        {
            await DeleteRecycleSelectionAsync().ConfigureAwait(true);
            return;
        }

        if (!IsFileSystem && !IsGallery)
        {
            return;
        }

        var paths = _selected.Select(vm => vm.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (permanent && _services.Settings.ConfirmPermanentDelete)
        {
            var message = paths.Count == 1
                ? $"Удалить «{PathUtil.GetName(paths[0])}» безвозвратно? Восстановить элемент из корзины будет невозможно."
                : $"Безвозвратно удалить {Formatting.FormatItems(paths.Count)}? Восстановить элементы из корзины будет невозможно.";
            var confirmed = await _services.Dialogs.ConfirmAsync("Безвозвратное удаление", message, "Удалить").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }
        }

        _services.OperationQueue.Enqueue(FileOperationRequest.Delete(paths, toRecycleBin: !permanent));
    }

    private async Task DeleteRecycleSelectionAsync()
    {
        var items = _selected.Where(vm => vm.RecycleItem != null).ToList();
        if (items.Count == 0)
        {
            return;
        }

        var message = items.Count == 1
            ? $"Безвозвратно удалить «{items[0].Name}» из корзины?"
            : $"Безвозвратно удалить {Formatting.FormatItems(items.Count)} из корзины?";
        if (!await _services.Dialogs.ConfirmAsync("Очистка корзины", message, "Удалить").ConfigureAwait(true))
        {
            return;
        }

        foreach (var item in items)
        {
            try
            {
                await _services.RecycleBin.DeletePermanentlyAsync(item.RecycleItem!).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, item.FullPath);
                _services.Logger.Error($"Не удалось удалить «{item.Name}» из корзины.", ex);
                ShowError(mapped.UserMessage);
            }
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    public async Task RestoreRecycleItemAsync(FileItemViewModel item)
    {
        if (item.RecycleItem is not { } recycleItem)
        {
            return;
        }

        try
        {
            await _services.RecycleBin.RestoreAsync(recycleItem).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, item.FullPath);
            _services.Logger.Error($"Не удалось восстановить «{item.Name}» из корзины.", ex);
            ShowError(mapped.UserMessage);
        }
    }

    public async Task EmptyRecycleBinAsync()
    {
        if (!IsRecycleBin)
        {
            return;
        }

        var confirmed = await _services.Dialogs.ConfirmAsync(
            "Очистка корзины",
            "Безвозвратно удалить все элементы из корзины?",
            "Очистить").ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _services.RecycleBin.EmptyAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex);
            _services.Logger.Error("Не удалось очистить корзину.", ex);
            ShowError(mapped.UserMessage);
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    public async Task NewFolderAsync()
    {
        if (!IsFileSystem)
        {
            return;
        }

        await CreateItemAsync("Новая папка", isDirectory: true).ConfigureAwait(true);
    }

    public async Task NewTextDocumentAsync()
    {
        if (!IsFileSystem)
        {
            return;
        }

        await CreateItemAsync("Новый текстовый документ.txt", isDirectory: false).ConfigureAwait(true);
    }

    private async Task CreateItemAsync(string desiredName, bool isDirectory)
    {
        var directory = Location.Path;
        try
        {
            var name = PathUtil.MakeUniqueName(
                directory,
                desiredName,
                path => _services.FileSystem.FileExists(path) || _services.FileSystem.DirectoryExists(path),
                isDirectory);
            var path = PathUtil.Combine(directory, name);

            await Task.Run(() =>
            {
                if (isDirectory)
                {
                    _services.FileSystem.CreateDirectory(path);
                }
                else
                {
                    using var stream = _services.FileSystem.CreateFile(path);
                }
            }).ConfigureAwait(true);

            _pendingSelectPath = path;
            _pendingRename = true;
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, directory);
            _services.Logger.Warn($"Не удалось создать элемент в «{directory}».", ex);
            ShowError(mapped.UserMessage);
        }
    }

    /// <summary>Забирает путь, который нужно выделить (и, возможно, переименовать) после перестроения списка.</summary>
    public (string Path, bool Rename)? ConsumePendingSelection()
    {
        if (_pendingSelectPath == null)
        {
            return null;
        }

        var result = (_pendingSelectPath, _pendingRename);
        _pendingSelectPath = null;
        _pendingRename = false;
        return result;
    }

    public async Task CommitRenameAsync(FileItemViewModel item, string newName)
    {
        item.EndEdit();
        var trimmed = (newName ?? string.Empty).Trim();

        if (string.Equals(trimmed, item.Entry.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (!PathUtil.IsValidFileName(trimmed, out var error))
        {
            await _services.Dialogs.AlertAsync("Недопустимое имя", error ?? "Недопустимое имя файла.").ConfigureAwait(true);
            return;
        }

        _services.OperationQueue.Enqueue(FileOperationRequest.Rename(item.FullPath, trimmed));
    }

    // ------------------------------------------------------------------
    // Реакция на операции очереди
    // ------------------------------------------------------------------

    private void OnOperationChanged(object? sender, FileOperation operation)
    {
        if (_disposed || !operation.IsFinished)
        {
            return;
        }

        if (operation.State is not (FileOperationState.Completed or FileOperationState.CompletedWithErrors or FileOperationState.Cancelled))
        {
            return;
        }

        if (IsGallery && operation.Request.Kind is FileOperationKind.Delete or FileOperationKind.Rename or FileOperationKind.Move)
        {
            _ = RefreshAsync();
            return;
        }

        if (!IsFileSystem)
        {
            return;
        }

        if (OperationAffectsCurrentFolder(operation))
        {
            _ = RefreshAsync();
        }
    }

    private bool OperationAffectsCurrentFolder(FileOperation operation)
    {
        var directory = Location.Path;
        var request = operation.Request;

        if (!string.IsNullOrWhiteSpace(request.DestinationDirectory)
            && PathUtil.TryNormalize(request.DestinationDirectory, out var destination)
            && PathUtil.PathEquals(destination, directory))
        {
            return true;
        }

        foreach (var source in request.Sources)
        {
            if (PathUtil.TryNormalize(source, out var normalized) && PathUtil.PathEquals(PathUtil.GetParent(normalized) ?? string.Empty, directory))
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loadCts?.Cancel();
        _searchCts?.Cancel();
        _services.SettingsChanged -= OnSettingsChanged;
        _services.PinnedFoldersChanged -= OnPinnedFoldersChanged;
        _services.OperationQueue.OperationChanged -= OnOperationChanged;
    }
}
