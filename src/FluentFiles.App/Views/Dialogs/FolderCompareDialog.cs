using System.Text;
using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Сравнение двух папок: количество файлов, суммарный размер, различия по размеру/времени/содержимому.</summary>
public sealed class FolderCompareDialog : ContentDialog
{
    private readonly AppServices _services;
    private readonly TextBox _leftBox;
    private readonly TextBox _rightBox;
    private readonly CheckBox _recursive = new() { Content = "Учитывать вложенные папки", IsChecked = true };
    private readonly CheckBox _compareHash = new() { Content = "Сравнивать содержимое по SHA-256 (медленнее)", IsChecked = false };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly ListView _results = new() { SelectionMode = ListViewSelectionMode.None, MaxHeight = 300, MinHeight = 140 };
    private CancellationTokenSource? _cts;

    public FolderCompareDialog(string initialLeft, string initialRight, AppServices services)
    {
        _services = services;
        _leftBox = new TextBox { Text = initialLeft, PlaceholderText = @"C:\Папка1", Header = "Левая папка" };
        _rightBox = new TextBox { Text = initialRight, PlaceholderText = @"D:\Папка2", Header = "Правая папка" };

        Title = "Сравнение папок";
        PrimaryButtonText = "Сравнить";
        CloseButtonText = "Закрыть";
        DefaultButton = ContentDialogButton.Primary;

        var panel = new StackPanel { Spacing = 10, MinWidth = 600 };
        panel.Children.Add(_leftBox);
        panel.Children.Add(_rightBox);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        options.Children.Add(_recursive);
        options.Children.Add(_compareHash);
        panel.Children.Add(options);

        panel.Children.Add(_summary);
        panel.Children.Add(_results);
        Content = panel;

        PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await CompareAsync();
        };

        Closed += (_, _) =>
        {
            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Диалог уже закрыт.
            }
        };
    }

    private async Task CompareAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var left = (_leftBox.Text ?? string.Empty).Trim().Trim('"');
        var right = (_rightBox.Text ?? string.Empty).Trim().Trim('"');

        if (left.Length == 0 || right.Length == 0)
        {
            _summary.Text = "Укажите обе папки.";
            return;
        }

        if (!_services.FileSystem.DirectoryExists(left) || !_services.FileSystem.DirectoryExists(right))
        {
            _summary.Text = "Одна из указанных папок не существует.";
            return;
        }

        _summary.Text = "Сравнение…";
        _results.ItemsSource = null;

        try
        {
            var progress = new Progress<int>(count => _summary.Text = $"Сравнение… обработано файлов: {count}");
            var comparer = new FolderComparer(_services.FileSystem);
            var options = new FolderCompareOptions(_recursive.IsChecked == true, _compareHash.IsChecked == true);
            var result = await comparer.CompareAsync(left, right, options, progress, ct);

            var builder = new StringBuilder();
            builder.AppendLine($"Слева: {result.LeftFileCount} файлов, {Formatting.FormatSize(result.LeftTotalSize)}");
            builder.AppendLine($"Справа: {result.RightFileCount} файлов, {Formatting.FormatSize(result.RightTotalSize)}");
            builder.AppendLine($"Одинаковых: {result.SameCount}   Различающихся: {result.DifferentCount}   Только слева: {result.OnlyLeftCount}   Только справа: {result.OnlyRightCount}");
            _summary.Text = builder.ToString();

            const int displayLimit = 2000;
            var rows = result.Entries.Take(displayLimit).Select(entry =>
            {
                var prefix = entry.Status switch
                {
                    FolderCompareStatus.Same => "=  ",
                    FolderCompareStatus.DifferentSize => "≠  (размер) ",
                    FolderCompareStatus.DifferentTime => "≠  (время)  ",
                    FolderCompareStatus.DifferentContent => "≠  (содержимое) ",
                    FolderCompareStatus.OnlyInLeft => "＋  только слева:  ",
                    FolderCompareStatus.OnlyInRight => "－  только справа: ",
                    _ => "   "
                };

                var details = entry.Status switch
                {
                    FolderCompareStatus.DifferentSize => $"  [{Formatting.FormatSize(entry.LeftSize)} ↔ {Formatting.FormatSize(entry.RightSize)}]",
                    FolderCompareStatus.DifferentTime => $"  [{Formatting.FormatDate(entry.LeftModified)} ↔ {Formatting.FormatDate(entry.RightModified)}]",
                    FolderCompareStatus.Same => $"  [{Formatting.FormatSize(entry.LeftSize)}]",
                    _ => string.Empty
                };

                return $"{prefix}{entry.RelativePath}{(entry.IsDirectory ? "\\" : string.Empty)}{details}";
            }).ToList();

            if (result.Entries.Count > displayLimit)
            {
                rows.Add($"… показаны первые {displayLimit} из {result.Entries.Count} записей.");
            }

            if (rows.Count == 0)
            {
                rows.Add("Обе папки пусты.");
            }

            _results.ItemsSource = rows;
        }
        catch (OperationCanceledException)
        {
            _summary.Text = "Сравнение отменено.";
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex);
            _summary.Text = mapped.UserMessage;
            _services.Logger.Error("Ошибка сравнения папок.", ex);
        }
    }
}
