using FluentFiles.App.Services;
using FluentFiles.Core.Models;
using FluentFiles.Core.Operations;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Массовое переименование по шаблону с живым предпросмотром и проверкой конфликтов.</summary>
public sealed class BulkRenameDialog : ContentDialog
{
    private readonly List<FileEntry> _entries;
    private readonly AppServices _services;
    private readonly TextBox _templateBox = new() { Text = "{name} ({n})", PlaceholderText = "{name} ({n})" };
    private readonly NumberBox _startBox = new() { Value = 1, Minimum = 0, Maximum = 1_000_000, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 120 };
    private readonly NumberBox _stepBox = new() { Value = 1, Minimum = 1, Maximum = 10_000, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 120 };
    private readonly CheckBox _preserveExtension = new() { Content = "Сохранять расширение", IsChecked = true };
    private readonly ListView _preview = new() { SelectionMode = ListViewSelectionMode.None, MaxHeight = 260, MinHeight = 120 };
    private readonly TextBlock _summary = new() { FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
    private BulkRenamePlan? _plan;

    public BulkRenameDialog(List<FileEntry> entries, AppServices services)
    {
        _entries = entries;
        _services = services;

        Title = "Массовое переименование";
        PrimaryButtonText = "Переименовать";
        CloseButtonText = "Отмена";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;

        var panel = new StackPanel { Spacing = 10, MinWidth = 540 };

        panel.Children.Add(new TextBlock { Text = $"Выбрано элементов: {entries.Count}" });
        panel.Children.Add(new TextBlock { Text = "Шаблон имени", FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(_templateBox);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        options.Children.Add(Labeled("Начать с", _startBox));
        options.Children.Add(Labeled("Шаг", _stepBox));
        options.Children.Add(_preserveExtension);
        panel.Children.Add(options);

        panel.Children.Add(new TextBlock
        {
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            Text = "Токены: {name} — имя без расширения, {ext} — расширение, {n}/{nn}/{nnn} — счётчик, {date:ФОРМАТ} — дата изменения, {parent} — родительская папка. Литеральные скобки: {{ и }}."
        });

        panel.Children.Add(new TextBlock { Text = "Предпросмотр", FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(_preview);
        panel.Children.Add(_summary);

        Content = panel;

        _templateBox.TextChanged += (_, _) => UpdatePreview();
        _preserveExtension.Checked += (_, _) => UpdatePreview();
        _preserveExtension.Unchecked += (_, _) => UpdatePreview();
        _startBox.ValueChanged += (_, _) => UpdatePreview();
        _stepBox.ValueChanged += (_, _) => UpdatePreview();
        PrimaryButtonClick += OnPrimaryButtonClick;

        UpdatePreview();
    }

    private static StackPanel Labeled(string label, FrameworkElement control)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.8 });
        panel.Children.Add(control);
        return panel;
    }

    private static int ToInt(NumberBox box, int fallback)
    {
        var value = box.Value;
        return double.IsNaN(value) ? fallback : (int)Math.Round(value);
    }

    private void UpdatePreview()
    {
        var options = new BulkRenameOptions(
            _templateBox.Text ?? string.Empty,
            ToInt(_startBox, 1),
            Math.Max(1, ToInt(_stepBox, 1)),
            _preserveExtension.IsChecked == true);

        var fileSystem = _services.FileSystem;
        var plan = BulkRenamePlanner.CreatePlan(
            _entries,
            options,
            path => fileSystem.FileExists(path) || fileSystem.DirectoryExists(path));

        _plan = plan;

        var rows = plan.Items.Select(item =>
        {
            if (item.Error != null)
            {
                return $"⚠ {item.OriginalName} → {item.NewName}    — {item.Error}";
            }

            return item.HasChange ? $"{item.OriginalName} → {item.NewName}" : $"{item.OriginalName}  (без изменений)";
        }).ToList();

        _preview.ItemsSource = rows;

        var errors = plan.Items.Count(i => i.Error != null);
        var changes = plan.Items.Count(i => i.HasChange);
        _summary.Text = plan.HasErrors
            ? $"Ошибок: {errors}. Исправьте шаблон, чтобы продолжить."
            : $"Будет переименовано: {changes} из {plan.Items.Count}.";
        IsPrimaryButtonEnabled = plan.HasChanges && !plan.HasErrors;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_plan == null || _plan.HasErrors)
        {
            args.Cancel = true;
            return;
        }

        var items = _plan.Items.Where(i => i.IsValid && i.HasChange).ToList();
        if (items.Count == 0)
        {
            return;
        }

        _services.OperationQueue.Enqueue(FileOperationRequest.RenameMany(
            items.Select(i => i.SourcePath).ToList(),
            items.Select(i => i.NewName).ToList()));
    }
}
