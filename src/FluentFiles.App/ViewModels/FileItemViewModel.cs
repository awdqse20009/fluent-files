using FluentFiles.App.Services;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using Microsoft.UI.Xaml.Media;

namespace FluentFiles.App.ViewModels;

/// <summary>Отображаемый элемент списка файлов (реальный файл, диск, элемент корзины или папка быстрого доступа).</summary>
public sealed class FileItemViewModel : ObservableObject
{
    private ImageSource? _icon;
    private bool _iconRequested;
    private bool _isEditing;
    private string _editName;
    private bool _showExtensions;

    public FileItemViewModel(FileEntry entry, RecycleBinItem? recycleItem = null, DriveEntry? drive = null, bool showExtensions = true)
    {
        Entry = entry;
        RecycleItem = recycleItem;
        Drive = drive;
        _showExtensions = showExtensions;
        _editName = entry.Name;
    }

    public FileEntry Entry { get; }

    public RecycleBinItem? RecycleItem { get; }

    public DriveEntry? Drive { get; }

    public string FullPath => Entry.FullPath;

    public string Name => Entry.Name;

    public bool IsDirectory => Entry.IsDirectory;

    public bool IsDrive => Drive != null;

    public bool IsRecycleItem => RecycleItem != null;

    public bool IsHidden => Entry.IsHidden;

    /// <summary>Имя для показа: без расширения, если настройка «показывать расширения» выключена.</summary>
    public string DisplayName
    {
        get
        {
            if (Entry.IsDirectory || _showExtensions || Entry.Extension.Length == 0)
            {
                return Entry.Name;
            }

            return Entry.Name[..^Entry.Extension.Length];
        }
    }

    public string ModifiedText => Entry.Modified == DateTime.MinValue ? string.Empty : Formatting.FormatDate(Entry.Modified);

    public string TypeText => Drive != null
        ? Drive.KindDisplayName
        : Formatting.GetTypeDisplayName(Entry.Extension, Entry.IsDirectory);

    public string SizeText
    {
        get
        {
            if (Drive != null)
            {
                return Drive.IsReady
                    ? $"{Formatting.FormatSize(Drive.FreeSpace)} свободно из {Formatting.FormatSize(Drive.TotalSize)}"
                    : "Недоступен";
            }

            return Entry.IsDirectory ? string.Empty : Formatting.FormatSize(Entry.Size);
        }
    }

    public string ToolTipText
    {
        get
        {
            var text = $"{Entry.Name}\n{Entry.FullPath}";
            if (!Entry.IsDirectory)
            {
                text += $"\nРазмер: {Formatting.FormatSize(Entry.Size)}";
            }

            if (Entry.Modified != DateTime.MinValue)
            {
                text += $"\nИзменён: {Formatting.FormatDate(Entry.Modified)}";
            }

            if (RecycleItem?.DateDeleted is { } deleted)
            {
                text += $"\nУдалён: {Formatting.FormatDate(deleted)}";
            }

            return text;
        }
    }

    public ImageSource? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        private set => SetProperty(ref _isEditing, value);
    }

    public string EditName
    {
        get => _editName;
        set => SetProperty(ref _editName, value);
    }

    public bool IconRequested => _iconRequested;

    public void MarkIconRequested() => _iconRequested = true;

    public void ResetIconRequest()
    {
        _iconRequested = false;
    }

    public void SetIcon(ImageSource? icon) => Icon = icon;

    public void BeginEdit()
    {
        EditName = Entry.Name;
        IsEditing = true;
    }

    public void CancelEdit() => IsEditing = false;

    public void EndEdit() => IsEditing = false;

    public void SetShowExtensions(bool show)
    {
        if (_showExtensions == show)
        {
            return;
        }

        _showExtensions = show;
        OnPropertyChanged(nameof(DisplayName));
    }

    /// <summary>Имя для UI Automation и отладки (вместо имени типа).</summary>
    public override string ToString() => DisplayName;
}
