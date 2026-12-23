using FluentFiles.App.Views.Dialogs;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Operations;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentFiles.App.Services;

/// <summary>Общие информационные и подтверждающие диалоги. XamlRoot берётся у активного окна.</summary>
public sealed class DialogService
{
    public Func<XamlRoot?>? RootProvider { get; set; }

    public XamlRoot? Root => RootProvider?.Invoke();

    public async Task AlertAsync(string title, string message, string closeText = "ОК")
    {
        var root = Root ?? throw new InvalidOperationException("Окно приложения ещё не готово.");
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close
        };
        await dialog.ShowAsync();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string primaryText = "ОК", string closeText = "Отмена")
    {
        var root = Root ?? throw new InvalidOperationException("Окно приложения ещё не готово.");
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primaryText,
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Primary
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task<string?> PromptAsync(string title, string message, string initialText = "", string primaryText = "ОК")
    {
        var root = Root ?? throw new InvalidOperationException("Окно приложения ещё не готово.");
        var box = new TextBox { Text = initialText, SelectionStart = 0, SelectionLength = initialText.Length };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = panel,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? box.Text : null;
    }
}

/// <summary>Разрешение конфликтов имён через модальный диалог (вызывается из рабочего потока очереди).</summary>
public sealed class DialogConflictResolver : IConflictResolver
{
    private readonly UiDispatcher _ui;
    private readonly DialogService _dialogs;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DialogConflictResolver(UiDispatcher ui, DialogService dialogs, IAppLogger logger)
    {
        _ui = ui;
        _dialogs = dialogs;
        _logger = logger;
    }

    public async Task<ConflictResolution> ResolveAsync(ConflictInfo conflict, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (dialog, operation) = await _ui.EnqueueAsync(() =>
            {
                var root = _dialogs.Root ?? throw new InvalidOperationException("Активное окно не найдено.");
                var d = new ConflictDialog(conflict) { XamlRoot = root };
                var op = d.ShowAsync();
                return (d, op);
            }).ConfigureAwait(false);

            var result = await operation.AsTask(cancellationToken).ConfigureAwait(false);
            return new ConflictResolution(dialog.GetDecision(result), dialog.ApplyToAll);
        }
        catch (OperationCanceledException)
        {
            return new ConflictResolution(ConflictDecision.Cancel);
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось показать диалог конфликта имён; операция отменена.", ex);
            return new ConflictResolution(ConflictDecision.Cancel);
        }
        finally
        {
            _gate.Release();
        }
    }
}
