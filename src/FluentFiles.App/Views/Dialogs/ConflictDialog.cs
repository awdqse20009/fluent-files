using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Operations;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Диалог конфликта имён: Заменить / Пропустить / Переименовать / Отмена + «Применить ко всем».</summary>
public sealed class ConflictDialog : ContentDialog
{
    private readonly CheckBox _applyToAll = new() { Content = "Применить ко всем" };
    private ConflictDecision _decision = ConflictDecision.Cancel;

    public ConflictDialog(ConflictInfo conflict)
    {
        Title = conflict.SourceIsDirectory && conflict.TargetIsDirectory ? "Конфликт папок" : "Конфликт имён";
        PrimaryButtonText = "Заменить";
        SecondaryButtonText = "Пропустить";
        CloseButtonText = "Отмена";
        DefaultButton = ContentDialogButton.Primary;

        var panel = new StackPanel { Spacing = 12, MinWidth = 440 };

        panel.Children.Add(new TextBlock
        {
            Text = conflict.SourceIsDirectory && conflict.TargetIsDirectory
                ? "Папка с таким именем уже существует в папке назначения:"
                : "Элемент с таким именем уже существует в папке назначения:",
            TextWrapping = TextWrapping.Wrap
        });

        panel.Children.Add(BuildCard(
            "Исходный элемент",
            conflict.SourcePath,
            conflict.SourceSize,
            conflict.SourceModified,
            conflict.SourceIsDirectory));

        panel.Children.Add(BuildCard(
            "Существующий элемент",
            conflict.TargetPath,
            conflict.TargetSize,
            conflict.TargetModified,
            conflict.TargetIsDirectory));

        var renameButton = new Button { Content = "Переименовать" };
        renameButton.Click += (_, _) =>
        {
            _decision = ConflictDecision.Rename;
            Hide();
        };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(_applyToAll);
        footer.Children.Add(renameButton);
        panel.Children.Add(footer);

        Content = panel;
    }

    public bool ApplyToAll => _applyToAll.IsChecked == true;

    public ConflictDecision GetDecision(ContentDialogResult result)
    {
        if (_decision == ConflictDecision.Rename)
        {
            return ConflictDecision.Rename;
        }

        return result switch
        {
            ContentDialogResult.Primary => ConflictDecision.Replace,
            ContentDialogResult.Secondary => ConflictDecision.Skip,
            _ => ConflictDecision.Cancel
        };
    }

    private static StackPanel BuildCard(string header, string path, long size, DateTime modified, bool isDirectory)
    {
        var name = PathUtil.GetName(path);
        var details = isDirectory ? "Папка" : Formatting.FormatSize(size);
        if (modified != DateTime.MinValue)
        {
            details += $"   •   изменён {Formatting.FormatDate(modified)}";
        }

        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = header, FontSize = 12, Opacity = 0.7 });
        panel.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Text = path, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = details, FontSize = 12, Opacity = 0.7 });
        return panel;
    }
}
