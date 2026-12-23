using System.Text;
using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Вычисление SHA-256 для выбранных файлов или сравнение двух файлов по размеру и SHA-256.</summary>
public sealed class HashDialog : ContentDialog
{
    private readonly List<string> _files;
    private readonly AppServices _services;
    private readonly bool _comparisonMode;
    private readonly TextBox _output = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Consolas"),
        MinHeight = 150,
        MaxHeight = 280
    };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? _cts;

    public HashDialog(List<string> files, AppServices services, bool comparisonMode)
    {
        _files = files;
        _services = services;
        _comparisonMode = comparisonMode;

        Title = comparisonMode ? "Сравнение файлов" : "Хеш SHA-256";
        PrimaryButtonText = "Копировать результат";
        CloseButtonText = "Закрыть";
        DefaultButton = ContentDialogButton.Close;

        var panel = new StackPanel { Spacing = 10, MinWidth = 560 };
        panel.Children.Add(new TextBlock
        {
            Text = comparisonMode ? "Сравнение двух файлов по размеру и контрольной сумме SHA-256:" : "Контрольные суммы SHA-256 выбранных файлов:",
            TextWrapping = TextWrapping.Wrap
        });

        foreach (var file in files)
        {
            panel.Children.Add(new TextBlock { Text = file, FontSize = 12, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        panel.Children.Add(_progress);
        panel.Children.Add(_status);
        panel.Children.Add(_output);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            try
            {
                _services.Clipboard.SetText(_output.Text);
                _status.Text = "Результат скопирован в буфер обмена.";
            }
            catch (Exception ex)
            {
                _status.Text = FileErrorMapper.Map(ex).UserMessage;
            }
        };

        Opened += async (_, _) => await ComputeAsync();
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

    private async Task ComputeAsync()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var builder = new StringBuilder();
        _progress.Value = 0;
        _progress.Visibility = Visibility.Visible;
        _status.Text = "Подготовка…";

        try
        {
            if (_comparisonMode && _files.Count == 2)
            {
                var left = _files[0];
                var right = _files[1];
                var leftEntry = await Task.Run(() => _services.FileSystem.GetEntry(left), ct);
                var rightEntry = await Task.Run(() => _services.FileSystem.GetEntry(right), ct);

                if (leftEntry == null || rightEntry == null)
                {
                    _status.Text = "Один из файлов не найден.";
                    return;
                }

                _status.Text = $"Вычисление SHA-256: {PathUtil.GetName(left)}…";
                var progressLeft = new Progress<long>(bytes =>
                {
                    if (leftEntry.Size > 0)
                    {
                        _progress.Value = Math.Min(50, bytes * 50.0 / leftEntry.Size);
                    }
                });
                var leftHash = await FileHasher.ComputeSha256Async(_services.FileSystem, left, progressLeft, ct);

                _status.Text = $"Вычисление SHA-256: {PathUtil.GetName(right)}…";
                var progressRight = new Progress<long>(bytes =>
                {
                    if (rightEntry.Size > 0)
                    {
                        _progress.Value = 50 + Math.Min(50, bytes * 50.0 / rightEntry.Size);
                    }
                });
                var rightHash = await FileHasher.ComputeSha256Async(_services.FileSystem, right, progressRight, ct);

                var equal = string.Equals(leftHash, rightHash, StringComparison.Ordinal);

                builder.AppendLine($"Файл 1: {left}");
                builder.AppendLine($"  Размер:  {Formatting.FormatSize(leftEntry.Size)}");
                builder.AppendLine($"  SHA-256: {leftHash}");
                builder.AppendLine();
                builder.AppendLine($"Файл 2: {right}");
                builder.AppendLine($"  Размер:  {Formatting.FormatSize(rightEntry.Size)}");
                builder.AppendLine($"  SHA-256: {rightHash}");
                builder.AppendLine();
                builder.AppendLine(equal
                    ? "Результат: файлы идентичны (размер и SHA-256 совпадают)."
                    : "Результат: файлы различаются.");
                _status.Text = equal ? "Файлы идентичны." : "Файлы различаются.";
            }
            else
            {
                foreach (var file in _files)
                {
                    ct.ThrowIfCancellationRequested();
                    _progress.Value = 0;
                    _status.Text = $"Вычисление SHA-256: {PathUtil.GetName(file)}…";

                    var entry = await Task.Run(() => _services.FileSystem.GetEntry(file), ct);
                    if (entry == null)
                    {
                        builder.AppendLine($"{file}: файл не найден.");
                        builder.AppendLine();
                        continue;
                    }

                    var size = entry.Size;
                    var progress = new Progress<long>(bytes =>
                    {
                        if (size > 0)
                        {
                            _progress.Value = Math.Min(100, bytes * 100.0 / size);
                        }
                    });

                    var hash = await FileHasher.ComputeSha256Async(_services.FileSystem, file, progress, ct);
                    builder.AppendLine(file);
                    builder.AppendLine($"  Размер:  {Formatting.FormatSize(entry.Size)}");
                    builder.AppendLine($"  SHA-256: {hash}");
                    builder.AppendLine();
                }

                _status.Text = "Готово.";
            }
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Вычисление отменено.";
        }
        catch (Exception ex)
        {
            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex);
            _status.Text = mapped.UserMessage;
            _services.Logger.Error("Ошибка вычисления SHA-256.", ex);
        }
        finally
        {
            _output.Text = builder.ToString();
            _progress.Visibility = Visibility.Collapsed;
        }
    }
}
