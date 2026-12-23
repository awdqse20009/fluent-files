using FluentFiles.Core.Filtering;
using FluentFiles.Core.Models;
using Xunit;

namespace FluentFiles.Core.Tests;

public class FileFilterTests
{
    private static FileEntry File(string name, long size = 0, DateTime? modified = null, FileAttributesFlags attributes = FileAttributesFlags.None) => new()
    {
        FullPath = @"C:\Data\" + name,
        Name = name,
        IsDirectory = false,
        Size = size,
        Modified = modified ?? new DateTime(2026, 6, 1, 10, 0, 0),
        Attributes = attributes
    };

    private static FileEntry Dir(string name, DateTime? modified = null, FileAttributesFlags attributes = FileAttributesFlags.None) => new()
    {
        FullPath = @"C:\Data\" + name,
        Name = name,
        IsDirectory = true,
        Modified = modified ?? new DateTime(2026, 6, 1, 10, 0, 0),
        Attributes = attributes | FileAttributesFlags.Directory
    };

    private static readonly FileEntry[] Sample =
    {
        Dir("Documents"),
        File("report.pdf", 500_000, new DateTime(2026, 6, 10)),
        File("photo.JPG", 2_000_000, new DateTime(2026, 5, 1)),
        File("song.mp3", 4_000_000, new DateTime(2025, 12, 31)),
        File("archive.zip", 50_000_000, new DateTime(2026, 6, 15)),
        File("notes.txt", 1_500, new DateTime(2026, 6, 20)),
        File("hidden.txt", 100, new DateTime(2026, 6, 20), FileAttributesFlags.Hidden),
        File("system.dat", 100, new DateTime(2026, 6, 20), FileAttributesFlags.System),
        File("tool.exe", 30_000, new DateTime(2026, 1, 5))
    };

    [Fact]
    public void HiddenAndSystem_AreExcludedByDefault_AndShownWhenEnabled()
    {
        var visible = FileFilterEngine.Apply(Sample, new FileFilter());
        Assert.DoesNotContain(visible, e => e.Name == "hidden.txt");
        Assert.DoesNotContain(visible, e => e.Name == "system.dat");
        Assert.Equal(7, visible.Count);

        var all = FileFilterEngine.Apply(Sample, new FileFilter { ShowHidden = true });
        Assert.Contains(all, e => e.Name == "hidden.txt");
        Assert.Contains(all, e => e.Name == "system.dat");
        Assert.Equal(9, all.Count);
    }

    [Fact]
    public void SearchText_MatchesAllTermsCaseInsensitively()
    {
        var result = FileFilterEngine.Apply(Sample, new FileFilter { SearchText = "REP pdf" });
        var entry = Assert.Single(result);
        Assert.Equal("report.pdf", entry.Name);

        var none = FileFilterEngine.Apply(Sample, new FileFilter { SearchText = "report mp3" });
        Assert.Empty(none);
    }

    [Fact]
    public void SearchText_MatchesFoldersToo()
    {
        var result = FileFilterEngine.Apply(Sample, new FileFilter { SearchText = "doc" });
        var entry = Assert.Single(result);
        Assert.True(entry.IsDirectory);
    }

    [Theory]
    [InlineData(FileKindFilter.Folders, new[] { "Documents" })]
    [InlineData(FileKindFilter.Files, new[] { "report.pdf", "photo.JPG", "song.mp3", "archive.zip", "notes.txt", "tool.exe" })]
    [InlineData(FileKindFilter.Documents, new[] { "report.pdf", "notes.txt" })]
    [InlineData(FileKindFilter.Images, new[] { "photo.JPG" })]
    [InlineData(FileKindFilter.Video, new string[0])]
    [InlineData(FileKindFilter.Audio, new[] { "song.mp3" })]
    [InlineData(FileKindFilter.Archives, new[] { "archive.zip" })]
    [InlineData(FileKindFilter.Other, new[] { "tool.exe" })]
    public void KindFilter_SelectsExpectedEntries(FileKindFilter kind, string[] expectedNames)
    {
        var result = FileFilterEngine.Apply(Sample, new FileFilter { Kind = kind });
        Assert.Equal(expectedNames, result.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void SizeFilter_AppliesOnlyToFiles_FoldersRemainVisible()
    {
        var filter = new FileFilter { MinSize = 1_000_000, MaxSize = 5_000_000 };
        var result = FileFilterEngine.Apply(Sample, filter);

        Assert.Contains(result, e => e.Name == "Documents");
        Assert.Equal(new[] { "photo.JPG", "song.mp3" }, result.Where(e => !e.IsDirectory).Select(e => e.Name).ToArray());
    }

    [Fact]
    public void SizeFilter_WithFilesKind_ExcludesFolders()
    {
        var filter = new FileFilter { Kind = FileKindFilter.Files, MinSize = 1_000_000, MaxSize = 5_000_000 };
        var result = FileFilterEngine.Apply(Sample, filter);

        Assert.Equal(new[] { "photo.JPG", "song.mp3" }, result.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void DateFilter_AppliesToFilesAndFolders()
    {
        var filter = new FileFilter { ModifiedAfter = new DateTime(2026, 6, 1), ModifiedBefore = new DateTime(2026, 6, 30) };
        var result = FileFilterEngine.Apply(Sample, filter);

        Assert.Equal(
            new[] { "Documents", "report.pdf", "archive.zip", "notes.txt" },
            result.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void CombinedFilter_SearchKindDateSizeAndHidden()
    {
        var filter = new FileFilter
        {
            SearchText = "txt",
            Kind = FileKindFilter.Documents,
            MinSize = 1000,
            ModifiedAfter = new DateTime(2026, 6, 1),
            ShowHidden = false
        };

        var result = FileFilterEngine.Apply(Sample, filter);
        var entry = Assert.Single(result);
        Assert.Equal("notes.txt", entry.Name);
    }

    [Theory]
    [InlineData("photo.JPG", FileKindFilter.Images)]
    [InlineData("archive.7z", FileKindFilter.Archives)]
    [InlineData("clip.MP4", FileKindFilter.Video)]
    [InlineData("track.flac", FileKindFilter.Audio)]
    [InlineData("doc.docx", FileKindFilter.Documents)]
    [InlineData("noext", FileKindFilter.Other)]
    [InlineData("script.ps1", FileKindFilter.Other)]
    public void Classify_ByExtension(string name, FileKindFilter expected)
    {
        Assert.Equal(expected, FileFilterEngine.Classify(File(name)));
    }

    [Fact]
    public void Classify_Folder_ReturnsFolders()
    {
        Assert.Equal(FileKindFilter.Folders, FileFilterEngine.Classify(Dir("Docs")));
    }

    [Fact]
    public void IsActive_ReflectsConditions()
    {
        Assert.False(new FileFilter().IsActive);
        Assert.False(new FileFilter { ShowHidden = true }.IsActive);
        Assert.True(new FileFilter { SearchText = "a" }.IsActive);
        Assert.True(new FileFilter { Kind = FileKindFilter.Images }.IsActive);
        Assert.True(new FileFilter { MinSize = 0 }.IsActive);
        Assert.True(new FileFilter { ModifiedAfter = DateTime.Today }.IsActive);
    }
}

public class FileSorterTests
{
    private static FileEntry File(string name, long size = 0, DateTime? modified = null, string dir = @"C:\Data") => new()
    {
        FullPath = dir + @"\" + name,
        Name = name,
        Size = size,
        Modified = modified ?? new DateTime(2026, 1, 1)
    };

    private static FileEntry Dir(string name, DateTime? modified = null) => new()
    {
        FullPath = @"C:\Data\" + name,
        Name = name,
        IsDirectory = true,
        Modified = modified ?? new DateTime(2026, 1, 1),
        Attributes = FileAttributesFlags.Directory
    };

    [Fact]
    public void Name_UsesNaturalOrdering()
    {
        var entries = new[] { File("file10"), File("file2"), File("file1"), File("File3") };
        var sorted = FileSorter.Sort(entries, new SortDescription(SortField.Name));
        Assert.Equal(new[] { "file1", "file2", "File3", "file10" }, sorted.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void FoldersFirst_IsKeptForDescendingSort()
    {
        var entries = new[] { File("b.txt"), Dir("FolderB"), File("a.txt"), Dir("FolderA") };

        var asc = FileSorter.Sort(entries, new SortDescription(SortField.Name));
        Assert.Equal(new[] { "FolderA", "FolderB", "a.txt", "b.txt" }, asc.Select(e => e.Name).ToArray());

        var desc = FileSorter.Sort(entries, new SortDescription(SortField.Name, Descending: true));
        Assert.Equal(new[] { "FolderB", "FolderA", "b.txt", "a.txt" }, desc.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void FoldersFirst_CanBeDisabled()
    {
        var entries = new[] { File("a.txt"), Dir("FolderA") };
        var sorted = FileSorter.Sort(entries, new SortDescription(SortField.Name, FoldersFirst: false));
        Assert.Equal(new[] { "a.txt", "FolderA" }, sorted.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Size_SortsAscendingAndDescending_WithNameTieBreak()
    {
        var entries = new[] { File("b.bin", 100), File("a.bin", 100), File("big.bin", 900), Dir("Folder") };

        var asc = FileSorter.Sort(entries, new SortDescription(SortField.Size));
        Assert.Equal(new[] { "Folder", "a.bin", "b.bin", "big.bin" }, asc.Select(e => e.Name).ToArray());

        var desc = FileSorter.Sort(entries, new SortDescription(SortField.Size, Descending: true));
        Assert.Equal(new[] { "Folder", "big.bin", "a.bin", "b.bin" }, desc.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Modified_SortsByDate()
    {
        var entries = new[]
        {
            File("old.txt", modified: new DateTime(2024, 1, 1)),
            File("new.txt", modified: new DateTime(2026, 1, 1)),
            File("mid.txt", modified: new DateTime(2025, 1, 1))
        };

        var sorted = FileSorter.Sort(entries, new SortDescription(SortField.Modified));
        Assert.Equal(new[] { "old.txt", "mid.txt", "new.txt" }, sorted.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Type_SortsByDisplayTypeName()
    {
        var entries = new[] { File("note.txt"), File("pic.png"), File("doc.pdf"), Dir("Folder") };
        var sorted = FileSorter.Sort(entries, new SortDescription(SortField.Type));
        Assert.Equal("Folder", sorted[0].Name);
        Assert.Equal(new[] { "doc.pdf", "pic.png", "note.txt" }, sorted.Skip(1).Select(e => e.Name).ToArray());
    }
}

public class FileGrouperTests
{
    private static FileEntry File(string name, long size = 0, DateTime? modified = null) => new()
    {
        FullPath = @"C:\Data\" + name,
        Name = name,
        Size = size,
        Modified = modified ?? new DateTime(2026, 12, 23, 10, 0, 0)
    };

    private static FileEntry Dir(string name) => new()
    {
        FullPath = @"C:\Data\" + name,
        Name = name,
        IsDirectory = true,
        Modified = new DateTime(2026, 12, 23, 10, 0, 0),
        Attributes = FileAttributesFlags.Directory
    };

    [Fact]
    public void None_ReturnsNoGroups()
    {
        Assert.Empty(FileGrouper.Group(new[] { File("a.txt") }, GroupField.None, new DateTime(2026, 12, 23)));
    }

    [Fact]
    public void Name_GroupsByFirstLetter_WithHashFirst()
    {
        var entries = new[] { File("apple.txt"), File("Banana.txt"), File("10.txt"), File("avocado.txt"), Dir("Archive") };
        var groups = FileGrouper.Group(entries, GroupField.Name, new DateTime(2026, 12, 23));

        Assert.Equal(new[] { "#", "A", "B" }, groups.Select(g => g.Title).ToArray());
        Assert.Equal(new[] { "apple.txt", "avocado.txt", "Archive" }, groups[1].Items.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Modified_GroupsByRelativeDate()
    {
        var now = new DateTime(2026, 12, 23, 15, 0, 0);
        var entries = new[]
        {
            File("today.txt", modified: new DateTime(2026, 12, 23, 9, 0, 0)),
            File("yesterday.txt", modified: new DateTime(2026, 12, 22, 9, 0, 0)),
            File("week.txt", modified: new DateTime(2026, 12, 20, 9, 0, 0)),
            File("month.txt", modified: new DateTime(2026, 12, 1, 9, 0, 0)),
            File("lastmonth.txt", modified: new DateTime(2026, 11, 15, 9, 0, 0)),
            File("year.txt", modified: new DateTime(2026, 2, 1, 9, 0, 0)),
            File("longago.txt", modified: new DateTime(2025, 2, 1, 9, 0, 0))
        };

        var groups = FileGrouper.Group(entries, GroupField.Modified, now);

        Assert.Equal(
            new[] { "Сегодня", "Вчера", "На прошлой неделе", "В этом месяце", "В прошлом месяце", "В этом году", "Давно" },
            groups.Select(g => g.Title).ToArray());
        Assert.Equal("today.txt", groups[0].Items[0].Name);
        Assert.Equal("longago.txt", groups[6].Items[0].Name);
    }

    [Fact]
    public void Type_GroupsByFileCategory()
    {
        var entries = new[]
        {
            File("doc.pdf"), File("pic.png"), File("song.mp3"), File("pack.zip"), File("app.exe"), Dir("Folder")
        };

        var groups = FileGrouper.Group(entries, GroupField.Type, new DateTime(2026, 12, 23));

        Assert.Equal(
            new[] { "Папки", "Документы", "Изображения", "Аудио", "Архивы", "Другие файлы" },
            groups.Select(g => g.Title).ToArray());
    }

    [Fact]
    public void Size_GroupsBySizeBuckets()
    {
        var entries = new[]
        {
            Dir("Folder"),
            File("tiny.bin", 100),
            File("small.bin", 100 * 1024),
            File("medium.bin", 5 * 1024 * 1024),
            File("large.bin", 200L * 1024 * 1024),
            File("huge.bin", 2L * 1024 * 1024 * 1024)
        };

        var groups = FileGrouper.Group(entries, GroupField.Size, new DateTime(2026, 12, 23));

        Assert.Equal(
            new[]
            {
                "Папки",
                "Крошечные (до 16 КБ)",
                "Маленькие (16 КБ – 1 МБ)",
                "Средние (1 – 128 МБ)",
                "Большие (128 МБ – 1 ГБ)",
                "Огромные (больше 1 ГБ)"
            },
            groups.Select(g => g.Title).ToArray());
    }
}
