using System.Collections.ObjectModel;

namespace FluentFiles.App.ViewModels;

/// <summary>Группа элементов для сгруппированного ListView (CollectionViewSource с IsSourceGrouped).</summary>
public sealed class FileGroupViewModel : ObservableCollection<FileItemViewModel>
{
    public FileGroupViewModel(string title, IEnumerable<FileItemViewModel> items)
        : base(items)
    {
        Title = title;
    }

    public string Title { get; }

    public string CountText => $"{Count}";
}
