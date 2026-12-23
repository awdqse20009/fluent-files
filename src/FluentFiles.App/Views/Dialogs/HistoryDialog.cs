using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using Microsoft.UI.Xaml.Controls;

namespace FluentFiles.App.Views.Dialogs;

/// <summary>Закладки (закреплённые папки) и расширенная история переходов.</summary>
public sealed class HistoryDialog : ContentDialog
{
    private sealed class Entry
    {
        public required string Text { get; init; }

        public required Location Location { get; init; }

        public override string ToString() => Text;
    }

    public HistoryDialog(AppServices services, Func<Location, Task> navigate)
    {
        Title = "История и закладки";
        CloseButtonText = "Закрыть";
        DefaultButton = ContentDialogButton.Close;

        var entries = new List<Entry>();

        foreach (var pinned in services.Settings.PinnedFolders)
        {
            if (PathUtil.TryNormalize(pinned, out var normalized))
            {
                entries.Add(new Entry
                {
                    Text = $"Закреплено:  {PathUtil.GetDisplayName(normalized)} — {normalized}",
                    Location = Location.FromPath(normalized)
                });
            }
        }

        foreach (var serialized in services.Settings.RecentLocations)
        {
            var location = Location.Deserialize(serialized);
            var detail = location.IsFileSystem ? location.Path : location.DisplayName;
            entries.Add(new Entry
            {
                Text = $"Недавнее:  {location.DisplayName} — {detail}",
                Location = location
            });
        }

        if (entries.Count == 0)
        {
            Content = new TextBlock
            {
                Text = "История пока пуста. Открывайте папки, и они появятся здесь.",
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                MaxWidth = 480
            };
            return;
        }

        var list = new ListView
        {
            ItemsSource = entries,
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 420,
            MinHeight = 160,
            MinWidth = 560
        };

        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is Entry entry)
            {
                Hide();
                _ = navigate(entry.Location);
            }
        };

        Content = list;
    }
}
