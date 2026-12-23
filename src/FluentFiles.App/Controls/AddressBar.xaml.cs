using System.ComponentModel;
using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using FluentFiles.Core.Navigation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FluentFiles.App.Controls;

/// <summary>
/// Адресная строка: хлебные крошки в стиле Проводника и режим редактирования с автодополнением (Ctrl+L).
/// </summary>
public sealed partial class AddressBar : UserControl
{
    private readonly AppServices _services;
    private readonly DispatcherQueueTimer _suggestTimer;
    private readonly List<string> _suggestions = new();
    private TabViewModel? _tab;
    private FilePaneViewModel? _pane;
    private int _selectedSuggestion = -1;
    private bool _updatingText;
    private bool _editMode;

    public AddressBar(AppServices services)
    {
        _services = services;
        InitializeComponent();

        _suggestTimer = DispatcherQueue.CreateTimer();
        _suggestTimer.Interval = TimeSpan.FromMilliseconds(140);
        _suggestTimer.IsRepeating = false;
        _suggestTimer.Tick += (_, _) => _ = UpdateSuggestionsAsync();

        SuggestionsPopup.Closed += OnSuggestionsClosed;
    }

    public void Attach(TabViewModel tab)
    {
        if (_tab != null)
        {
            _tab.ActivePaneChanged -= OnActivePaneChanged;
        }

        _tab = tab;
        _tab.ActivePaneChanged += OnActivePaneChanged;
        BindPane();
    }

    public void FocusAddress()
    {
        EnterEditMode();
    }

    private void OnActivePaneChanged(object? sender, EventArgs e) => BindPane();

    private void BindPane()
    {
        if (_pane != null)
        {
            _pane.LocationChanged -= OnLocationChanged;
            _pane.PropertyChanged -= OnPanePropertyChanged;
        }

        _pane = _tab?.ActivePane;

        if (_pane != null)
        {
            _pane.LocationChanged += OnLocationChanged;
            _pane.PropertyChanged += OnPanePropertyChanged;
        }

        ExitEditMode();
        RebuildCrumbs();
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        ExitEditMode();
        RebuildCrumbs();
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FilePaneViewModel.Location) or nameof(FilePaneViewModel.Title))
        {
            RebuildCrumbs();
        }
    }

    // ------------------------------------------------------------------
    // Хлебные крошки
    // ------------------------------------------------------------------

    private void RebuildCrumbs()
    {
        CrumbsPanel.Children.Clear();
        if (_pane == null)
        {
            return;
        }

        var location = _pane.Location;
        var crumbs = new List<(string Glyph, string Text, Location Target)>();

        if (!location.IsFileSystem)
        {
            crumbs.Add((_pane.IconGlyph, location.DisplayName, location));
        }
        else
        {
            var full = location.Path;
            var root = PathUtil.GetRoot(full);

            if (!full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                crumbs.Add(("\uE977", "Этот компьютер", Location.ThisPc));
                crumbs.Add(("\uEDA2", PathUtil.GetDisplayName(root), Location.FromPath(root)));

                var relative = full.Length > root.Length ? full[root.Length..] : string.Empty;
                var current = root;
                foreach (var segment in relative.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    current = PathUtil.Combine(current, segment);
                    crumbs.Add(("\uE8B7", segment, Location.FromPath(current)));
                }
            }
            else
            {
                crumbs.Add(("\uE968", "Сеть", Location.Network));
                var parts = full.TrimEnd('\\').TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
                var current = "\\\\";
                for (var i = 0; i < parts.Length; i++)
                {
                    current = i == 0 ? "\\\\" + parts[i] : current + "\\" + parts[i];
                    crumbs.Add((i == 0 ? "\uE968" : "\uE8B7", parts[i], Location.FromPath(current)));
                }
            }
        }

        var display = new List<(string Glyph, string Text, Location Target, bool Ellipsis)>();
        if (crumbs.Count > 6)
        {
            display.Add((crumbs[0].Glyph, crumbs[0].Text, crumbs[0].Target, false));
            display.Add((crumbs[1].Glyph, crumbs[1].Text, crumbs[1].Target, false));
            display.Add((string.Empty, "…", Location.Home, true));
            for (var i = crumbs.Count - 3; i < crumbs.Count; i++)
            {
                display.Add((crumbs[i].Glyph, crumbs[i].Text, crumbs[i].Target, false));
            }
        }
        else
        {
            foreach (var crumb in crumbs)
            {
                display.Add((crumb.Glyph, crumb.Text, crumb.Target, false));
            }
        }

        for (var i = 0; i < display.Count; i++)
        {
            var item = display[i];

            if (i > 0)
            {
                CrumbsPanel.Children.Add(new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 10,
                    Opacity = 0.6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(1, 0, 1, 0)
                });
            }

            if (item.Ellipsis)
            {
                CrumbsPanel.Children.Add(CreateEllipsisButton(crumbs));
                continue;
            }

            var button = new Button
            {
                Content = item.Text,
                Style = (Style)Application.Current.Resources["ToolbarButtonStyle"],
                Padding = new Thickness(6, 4, 6, 4),
                Tag = item.Target
            };
            ToolTipService.SetToolTip(button, item.Target.IsFileSystem ? item.Target.Path : item.Target.DisplayName);
            button.Click += async (_, _) =>
            {
                if (button.Tag is Location target && _tab != null)
                {
                    await _tab.ActivePane.NavigateAsync(target);
                }
            };
            CrumbsPanel.Children.Add(button);
        }
    }

    private Button CreateEllipsisButton(List<(string Glyph, string Text, Location Target)> crumbs)
    {
        var flyout = new MenuFlyout();
        // Скрытые сегменты: всё между корнем/диском и тремя последними крошками.
        for (var i = 2; i < crumbs.Count - 3; i++)
        {
            var crumb = crumbs[i];
            var menuItem = new MenuFlyoutItem { Text = crumb.Text };
            ToolTipService.SetToolTip(menuItem, crumb.Target.IsFileSystem ? crumb.Target.Path : crumb.Target.DisplayName);
            menuItem.Click += async (_, _) =>
            {
                if (_tab != null)
                {
                    await _tab.ActivePane.NavigateAsync(crumb.Target);
                }
            };
            flyout.Items.Add(menuItem);
        }

        return new Button
        {
            Content = "…",
            Style = (Style)Application.Current.Resources["ToolbarButtonStyle"],
            Padding = new Thickness(6, 4, 6, 4),
            Flyout = flyout
        };
    }

    // ------------------------------------------------------------------
    // Режим редактирования
    // ------------------------------------------------------------------

    private void OnEditClick(object sender, RoutedEventArgs e) => EnterEditMode();

    private void EnterEditMode()
    {
        if (_pane == null)
        {
            return;
        }

        _editMode = true;
        _updatingText = true;
        EditBox.Text = _pane.Location.IsFileSystem ? _pane.Location.Path : _pane.AddressText;
        _updatingText = false;

        BreadcrumbBorder.Visibility = Visibility.Collapsed;
        EditBox.Visibility = Visibility.Visible;
        EditBox.Focus(FocusState.Programmatic);
        EditBox.SelectAll();
        _selectedSuggestion = -1;
    }

    private void ExitEditMode()
    {
        if (!_editMode)
        {
            return;
        }

        _editMode = false;
        _suggestTimer.Stop();
        if (SuggestionsPopup.IsOpen)
        {
            SuggestionsPopup.IsOpen = false;
        }

        EditBox.Visibility = Visibility.Collapsed;
        BreadcrumbBorder.Visibility = Visibility.Visible;
    }

    private void OnEditTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingText || !_editMode)
        {
            return;
        }

        _selectedSuggestion = -1;
        _suggestTimer.Stop();
        _suggestTimer.Start();
    }

    private async Task UpdateSuggestionsAsync()
    {
        if (!_editMode || _pane == null)
        {
            return;
        }

        var text = EditBox.Text ?? string.Empty;
        var history = _services.Settings.RecentLocations
            .Select(serialized =>
            {
                var location = Location.Deserialize(serialized);
                return location.IsFileSystem ? location.Path : "shell:" + location.Kind;
            })
            .ToList();

        var children = new List<FileEntry>();
        var parsed = AddressParser.Parse(text);
        if (parsed.DirectoryPart.Length > 0)
        {
            try
            {
                var list = await _services.FileSystem.ListAsync(parsed.DirectoryPart);
                children.AddRange(list.Where(entry => entry.IsDirectory));
            }
            catch (Exception)
            {
                // Папка ещё не существует или недоступна — подскажем только историю.
            }
        }

        var suggestions = AddressSuggester.Suggest(text, history, children, 8);
        if (!_editMode || !string.Equals(EditBox.Text, text, StringComparison.Ordinal))
        {
            return;
        }

        _suggestions.Clear();
        _suggestions.AddRange(suggestions);
        _selectedSuggestion = -1;
        SuggestionsList.ItemsSource = null;
        SuggestionsList.ItemsSource = _suggestions;
        SuggestionsList.SelectedIndex = -1;

        if (_suggestions.Count == 0)
        {
            SuggestionsPopup.IsOpen = false;
            return;
        }

        SuggestionsPopup.XamlRoot = XamlRoot;
        SuggestionsPopup.HorizontalOffset = 0;
        SuggestionsPopup.VerticalOffset = EditBox.ActualHeight + 2;
        SuggestionsList.Width = Math.Max(360, EditBox.ActualWidth - 12);
        SuggestionsPopup.IsOpen = true;
    }

    private async void OnEditKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            ExitEditMode();
            e.Handled = true;
            return;
        }

        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            var text = _selectedSuggestion >= 0 && _selectedSuggestion < _suggestions.Count
                ? _suggestions[_selectedSuggestion]
                : EditBox.Text ?? string.Empty;
            e.Handled = true;
            await CommitAsync(text);
            return;
        }

        if (e.Key is Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Up && SuggestionsPopup.IsOpen && _suggestions.Count > 0)
        {
            var delta = e.Key == Windows.System.VirtualKey.Down ? 1 : -1;
            _selectedSuggestion = Math.Clamp(_selectedSuggestion + delta, 0, _suggestions.Count - 1);
            SuggestionsList.SelectedIndex = _selectedSuggestion;
            e.Handled = true;
        }
    }

    private async void OnSuggestionClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string suggestion)
        {
            await CommitAsync(suggestion);
        }
    }

    private async void OnEditLostFocus(object sender, RoutedEventArgs e)
    {
        await Task.Delay(160);
        if (!_editMode || EditBox.FocusState != FocusState.Unfocused || SuggestionsPopup.IsOpen)
        {
            return;
        }

        ExitEditMode();
    }

    private void OnSuggestionsClosed(object? sender, object e)
    {
        if (_editMode && EditBox.FocusState == FocusState.Unfocused)
        {
            ExitEditMode();
        }
    }

    private async Task CommitAsync(string text)
    {
        if (_pane == null)
        {
            return;
        }

        if (!_services.LocationResolver.TryResolve(text, out var location, out var error))
        {
            await _services.Dialogs.AlertAsync("Не удалось перейти", error ?? "Недопустимый путь.");
            return;
        }

        ExitEditMode();

        if (location.IsFileSystem)
        {
            if (_services.FileSystem.DirectoryExists(location.Path))
            {
                await _pane.NavigateAsync(location);
            }
            else if (_services.FileSystem.FileExists(location.Path))
            {
                try
                {
                    await _services.Launcher.OpenAsync(location.Path);
                }
                catch (Exception ex)
                {
                    _pane.ShowError((ex as FileSystemException ?? FileErrorMapper.Map(ex, location.Path)).UserMessage);
                }
            }
            else
            {
                _pane.ShowError(FileErrorMapper.GetUserMessage(FileSystemErrorKind.NotFound, location.Path));
            }
        }
        else
        {
            await _pane.NavigateAsync(location);
        }
    }
}
