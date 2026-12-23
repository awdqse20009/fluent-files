using FluentFiles.App.Services;
using FluentFiles.Core.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Настройки: тема, скрытые файлы, расширения, восстановление вкладок и редактор горячих клавиш.</summary>
public sealed class SettingsDialog : ContentDialog
{
    public SettingsDialog(AppServices services)
    {
        var settings = services.Settings.Clone();

        Title = "Настройки";
        PrimaryButtonText = "Сохранить";
        CloseButtonText = "Отмена";
        DefaultButton = ContentDialogButton.Primary;

        var themeBox = new ComboBox
        {
            ItemsSource = new[] { "Как в системе", "Светлая", "Тёмная" },
            SelectedIndex = settings.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 },
            MinWidth = 200
        };

        var showHidden = new CheckBox { Content = "Показывать скрытые и системные элементы", IsChecked = settings.ShowHidden };
        var showExtensions = new CheckBox { Content = "Показывать расширения файлов", IsChecked = settings.ShowExtensions };
        var restoreTabs = new CheckBox { Content = "Восстанавливать вкладки и окно при запуске", IsChecked = settings.RestoreTabs };
        var confirmPermanent = new CheckBox { Content = "Подтверждать безвозвратное удаление", IsChecked = settings.ConfirmPermanentDelete };

        var hotkeyBoxes = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        var hotkeysPanel = new StackPanel { Spacing = 4 };

        foreach (var (command, displayName) in HotkeyCommands.All)
        {
            var box = new TextBox
            {
                Text = settings.Hotkeys.TryGetValue(command, out var gesture) ? gesture : string.Empty,
                Width = 190
            };
            hotkeyBoxes[command] = box;

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = displayName,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13
            });
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            hotkeysPanel.Children.Add(row);
        }

        var error = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Visibility = Visibility.Collapsed
        };

        var general = new StackPanel { Spacing = 8 };
        general.Children.Add(new TextBlock { Text = "Оформление", FontSize = 12, Opacity = 0.8 });
        general.Children.Add(themeBox);
        general.Children.Add(showHidden);
        general.Children.Add(showExtensions);
        general.Children.Add(restoreTabs);
        general.Children.Add(confirmPermanent);
        general.Children.Add(new TextBlock
        {
            Text = "Горячие клавиши (например: Ctrl+Shift+N, F2, Alt+Up)",
            FontSize = 12,
            Opacity = 0.8,
            Margin = new Thickness(0, 10, 0, 0)
        });
        general.Children.Add(new ScrollViewer
        {
            Content = hotkeysPanel,
            MaxHeight = 260,
            Padding = new Thickness(0, 0, 10, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        general.Children.Add(error);

        Content = new ScrollViewer
        {
            Content = general,
            MinWidth = 520,
            MaxHeight = 560
        };

        PrimaryButtonClick += (_, args) =>
        {
            var updated = settings.Clone();
            updated.Theme = themeBox.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
            updated.ShowHidden = showHidden.IsChecked == true;
            updated.ShowExtensions = showExtensions.IsChecked == true;
            updated.RestoreTabs = restoreTabs.IsChecked == true;
            updated.ConfirmPermanentDelete = confirmPermanent.IsChecked == true;

            var hotkeys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (command, displayName) in HotkeyCommands.All)
            {
                var text = hotkeyBoxes[command].Text;
                if (!HotkeyMap.TryNormalize(text, out var normalized))
                {
                    args.Cancel = true;
                    error.Text = $"Недопустимая комбинация для «{displayName}»: «{text}». Пример: Ctrl+Shift+N, F2, Alt+Up.";
                    error.Visibility = Visibility.Visible;
                    hotkeyBoxes[command].Focus(FocusState.Programmatic);
                    return;
                }

                hotkeys[command] = normalized;
            }

            updated.Hotkeys = hotkeys;
            services.UpdateSettings(updated);
        };
    }
}
