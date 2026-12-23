using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.App.ViewModels;

/// <summary>Вкладка: одна или две файловые панели, активная панель, область предпросмотра.</summary>
public sealed class TabViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly Location _initialLeft;
    private readonly Location _initialRight;
    private int _activePaneIndex;
    private bool _isDualPane;
    private bool _previewVisible;
    private bool _disposed;

    public TabViewModel(AppServices services, Location initialLeft, Location? initialRight = null, bool dualPane = false, int activePane = 0, bool? previewVisible = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _initialLeft = initialLeft;
        _initialRight = initialRight ?? initialLeft;
        _isDualPane = dualPane;
        _activePaneIndex = dualPane ? Math.Clamp(activePane, 0, 1) : 0;
        _previewVisible = previewVisible ?? services.Settings.PreviewPane;

        Left = new FilePaneViewModel(services, "A");
        Right = new FilePaneViewModel(services, "B");

        Left.LocationChanged += OnPaneLocationChanged;
        Right.LocationChanged += OnPaneLocationChanged;
        Left.SelectionChanged += OnPaneSelectionChanged;
        Right.SelectionChanged += OnPaneSelectionChanged;
    }

    public FilePaneViewModel Left { get; }

    public FilePaneViewModel Right { get; }

    public bool IsDualPane
    {
        get => _isDualPane;
        private set => SetProperty(ref _isDualPane, value);
    }

    public int ActivePaneIndex
    {
        get => _activePaneIndex;
        private set => SetProperty(ref _activePaneIndex, value);
    }

    public FilePaneViewModel ActivePane => _activePaneIndex == 0 ? Left : Right;

    public FilePaneViewModel OtherPane => _activePaneIndex == 0 ? Right : Left;

    public bool PreviewVisible
    {
        get => _previewVisible;
        set
        {
            if (SetProperty(ref _previewVisible, value))
            {
                OnPropertyChanged(nameof(PreviewColumnWidth));
            }
        }
    }

    public double PreviewColumnWidth => _previewVisible ? 320 : 0;

    public string Title => ActivePane.Title;

    public string IconGlyph => ActivePane.IconGlyph;

    public string AddressTooltip => ActivePane.Location.IsFileSystem ? ActivePane.Location.Path : ActivePane.Location.DisplayName;

    public bool IsActivePinned => ActivePane.Location.IsFileSystem && _services.IsPinned(ActivePane.Location.Path);

    public event EventHandler? ActivePaneChanged;

    public event EventHandler? SelectionChanged;

    public async Task InitializeAsync()
    {
        if (_isDualPane)
        {
            await Task.WhenAll(
                Left.InitializeAsync(_initialLeft),
                Right.InitializeAsync(_initialRight)).ConfigureAwait(true);
        }
        else
        {
            await Left.InitializeAsync(_initialLeft).ConfigureAwait(true);
            // Правая панель по умолчанию открывается в той же папке, чтобы переключатель «Две панели» не показывал пустоту.
            await Right.InitializeAsync(_initialRight).ConfigureAwait(true);
        }

        RaiseHeader();
    }

    public void SetActivePane(int index)
    {
        if (index is not (0 or 1) || index == _activePaneIndex)
        {
            return;
        }

        if (index == 1 && !IsDualPane)
        {
            return;
        }

        _activePaneIndex = index;
        OnPropertyChanged(nameof(ActivePaneIndex));
        OnPropertyChanged(nameof(ActivePane));
        OnPropertyChanged(nameof(OtherPane));
        RaiseHeader();
        ActivePaneChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleDualPane()
    {
        IsDualPane = !IsDualPane;
        if (!IsDualPane && _activePaneIndex == 1)
        {
            _activePaneIndex = 0;
            OnPropertyChanged(nameof(ActivePaneIndex));
            OnPropertyChanged(nameof(ActivePane));
            OnPropertyChanged(nameof(OtherPane));
        }

        RaiseHeader();
        ActivePaneChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseHeader()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IconGlyph));
        OnPropertyChanged(nameof(AddressTooltip));
        OnPropertyChanged(nameof(IsActivePinned));
        OnPropertyChanged(nameof(IsDualPane));
        OnPropertyChanged(nameof(ActivePaneIndex));
    }

    private void OnPaneLocationChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActivePane))
        {
            RaiseHeader();
        }
    }

    private void OnPaneSelectionChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActivePane))
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Left.Dispose();
        Right.Dispose();
    }

    public override string ToString() => Title;
}
