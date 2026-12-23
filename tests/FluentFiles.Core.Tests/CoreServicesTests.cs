using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Filtering;
using FluentFiles.Core.Models;
using FluentFiles.Core.Navigation;
using FluentFiles.Core.Operations;
using FluentFiles.Core.Services;
using Xunit;

namespace FluentFiles.Core.Tests;

public class NavigationHistoryTests
{
    [Fact]
    public void Navigate_Back_Forward_WorksLikeBrowser()
    {
        var history = new NavigationHistory<string>();
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);

        history.Navigate("A");
        history.Navigate("B");
        history.Navigate("C");

        Assert.Equal("C", history.Current);
        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);

        Assert.True(history.GoBack());
        Assert.Equal("B", history.Current);
        Assert.True(history.GoBack());
        Assert.Equal("A", history.Current);
        Assert.False(history.GoBack());

        Assert.True(history.GoForward());
        Assert.Equal("B", history.Current);
        Assert.True(history.CanGoBack);
        Assert.True(history.CanGoForward);
    }

    [Fact]
    public void Navigate_AfterGoBack_DropsForwardHistory()
    {
        var history = new NavigationHistory<string>();
        history.Navigate("A");
        history.Navigate("B");
        history.Navigate("C");
        history.GoBack();
        history.GoBack();

        history.Navigate("D");

        Assert.Equal("D", history.Current);
        Assert.False(history.CanGoForward);
        Assert.Equal(new[] { "A" }, history.BackEntries.ToArray());
    }

    [Fact]
    public void Navigate_ToSameEntry_IsIgnored()
    {
        var history = new NavigationHistory<string>();
        var events = 0;
        history.Changed += (_, _) => events++;

        Assert.True(history.Navigate("A"));
        Assert.False(history.Navigate("A"));
        Assert.Equal(1, events);
        Assert.False(history.CanGoBack);
    }

    [Fact]
    public void Capacity_IsEnforced()
    {
        var history = new NavigationHistory<int>(2);
        history.Navigate(1);
        history.Navigate(2);
        history.Navigate(3);
        history.Navigate(4);

        Assert.Equal(new[] { 2, 3 }, history.BackEntries.ToArray());
        Assert.True(history.GoBack());
        Assert.Equal(3, history.Current);
        Assert.True(history.GoBack());
        Assert.Equal(2, history.Current);
        Assert.False(history.GoBack());
    }

    [Fact]
    public void Reset_ClearsBothStacks()
    {
        var history = new NavigationHistory<string>();
        history.Navigate("A");
        history.Navigate("B");
        history.GoBack();

        history.Reset("Home");

        Assert.Equal("Home", history.Current);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
    }
}

public class BulkRenamePlannerTests
{
    private static FileEntry File(string path, DateTime? modified = null) => new()
    {
        FullPath = path,
        Name = PathUtil.GetName(path),
        Modified = modified ?? new DateTime(2026, 5, 1, 8, 30, 0)
    };

    private static FileEntry Dir(string path) => new()
    {
        FullPath = path,
        Name = PathUtil.GetName(path),
        IsDirectory = true,
        Modified = new DateTime(2026, 5, 1),
        Attributes = FileAttributesFlags.Directory
    };

    [Fact]
    public void CounterAndPreservedExtension()
    {
        var entries = new[] { File(@"C:\Data\photo.jpg"), File(@"C:\Data\img.png") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{name}_{nn}"));

        Assert.False(plan.HasErrors);
        Assert.Equal(new[] { "photo_01.jpg", "img_02.png" }, plan.Items.Select(i => i.NewName).ToArray());
        Assert.True(plan.HasChanges);
    }

    [Fact]
    public void ExplicitExtensionToken_DoesNotDuplicateExtension()
    {
        var entries = new[] { File(@"C:\Data\photo.jpg"), File(@"C:\Data\img.png") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{nnn} - {name}.{ext}", StartNumber: 1));

        Assert.Equal(new[] { "001 - photo.jpg", "002 - img.png" }, plan.Items.Select(i => i.NewName).ToArray());
    }

    [Fact]
    public void CounterStep_IsApplied()
    {
        var entries = new[] { File(@"C:\Data\a.txt"), File(@"C:\Data\b.txt"), File(@"C:\Data\c.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("file_{n}", StartNumber: 10, Step: 5));

        Assert.Equal(new[] { "file_10.txt", "file_15.txt", "file_20.txt" }, plan.Items.Select(i => i.NewName).ToArray());
    }

    [Fact]
    public void Folder_GetsNoExtension()
    {
        var entries = new[] { Dir(@"C:\Data\photos"), Dir(@"C:\Data\videos") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("vacation_{n}"));

        Assert.Equal(new[] { "vacation_1", "vacation_2" }, plan.Items.Select(i => i.NewName).ToArray());
    }

    [Fact]
    public void DateAndParentTokens_AreSupported()
    {
        var entries = new[] { File(@"C:\Data\Sub\report.docx", new DateTime(2026, 5, 1, 8, 30, 0)) };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{date:yyyyMMdd}_{parent}_{name}"));

        Assert.Equal("20260501_Sub_report.docx", plan.Items[0].NewName);
        Assert.Null(plan.Items[0].Error);
    }

    [Fact]
    public void EscapedBraces_AreLiterals()
    {
        var entries = new[] { File(@"C:\Data\a.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{{{name}}}"));

        Assert.Equal("{a}.txt", plan.Items[0].NewName);
    }

    [Fact]
    public void PreserveExtensionFalse_LeavesNameAsFormatted()
    {
        var entries = new[] { File(@"C:\Data\a.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("renamed", PreserveExtension: false));

        Assert.Equal("renamed", plan.Items[0].NewName);
    }

    [Fact]
    public void UnknownToken_IsReportedAsError()
    {
        var entries = new[] { File(@"C:\Data\a.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{unknown}_{n}"));

        Assert.True(plan.HasErrors);
        Assert.Contains("Неизвестный токен", plan.Items[0].Error);
    }

    [Fact]
    public void InvalidCharacters_AreReported()
    {
        var entries = new[] { File(@"C:\Data\a.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("bad/name"));

        Assert.True(plan.HasErrors);
        Assert.Contains("символы", plan.Items[0].Error);
    }

    [Fact]
    public void DuplicateNamesInBatch_MarkBothAsErrors()
    {
        var entries = new[] { File(@"C:\Data\a.txt"), File(@"C:\Data\b.txt") };
        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("same", PreserveExtension: false));

        Assert.True(plan.HasErrors);
        Assert.All(plan.Items, i => Assert.Contains("повторяется", i.Error));
        Assert.Empty(plan.ValidItems);
    }

    [Fact]
    public void ExistingTarget_IsReported_UnlessItIsPartOfBatch()
    {
        var entries = new[] { File(@"C:\Data\a.txt"), File(@"C:\Data\b.txt") };
        bool Exists(string path) => string.Equals(path, @"C:\Data\a.txt", StringComparison.OrdinalIgnoreCase);

        var conflict = BulkRenamePlanner.CreatePlan(new[] { entries[1] }, new BulkRenameOptions("{name}"), Exists);
        // Имя не меняется — это не конфликт.
        Assert.False(conflict.HasErrors);

        var conflictPlan = BulkRenamePlanner.CreatePlan(new[] { entries[1] }, new BulkRenameOptions("a"), Exists);
        Assert.True(conflictPlan.HasErrors);
        Assert.Contains("уже существует", conflictPlan.Items[0].Error);

        var batchPlan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("{name}"), Exists);
        Assert.False(batchPlan.HasErrors);
    }

    [Fact]
    public void CaseOnlyRename_IsAllowed()
    {
        var entries = new[] { File(@"C:\Data\file.txt") };
        bool Exists(string path) => string.Equals(path, @"C:\Data\file.txt", StringComparison.OrdinalIgnoreCase);

        var plan = BulkRenamePlanner.CreatePlan(entries, new BulkRenameOptions("File"), Exists);

        Assert.False(plan.HasErrors);
        Assert.Equal("File.txt", plan.Items[0].NewName);
        Assert.True(plan.Items[0].HasChange);
    }
}

public class AddressServiceTests
{
    [Theory]
    [InlineData(@"C:\Users\vl", @"C:\Users\", "vl")]
    [InlineData(@"C:\Users\", @"C:\Users\", "")]
    [InlineData(@"C:\", @"C:\", "")]
    [InlineData("C:", @"C:\", "")]
    [InlineData(@"\\server\share\fo", @"\\server\share\", "fo")]
    [InlineData("Users", "", "Users")]
    [InlineData("", "", "")]
    public void AddressParser_SplitsDirectoryAndPrefix(string input, string expectedDirectory, string expectedPrefix)
    {
        var parsed = AddressParser.Parse(input);
        Assert.Equal(expectedDirectory, parsed.DirectoryPart);
        Assert.Equal(expectedPrefix, parsed.NamePrefix);
    }

    [Fact]
    public void Suggester_ReturnsHistoryThenChildDirectories_WithoutDuplicates()
    {
        var history = new[]
        {
            @"C:\Users\vl\Documents",
            @"C:\Program Files",
            @"C:\Users\vl\Desktop",
            @"C:\Users\vl\Downloads"
        };
        var children = new[]
        {
            new FileEntry { FullPath = @"C:\Users", Name = "Users", IsDirectory = true },
            new FileEntry { FullPath = @"C:\Windows", Name = "Windows", IsDirectory = true },
            new FileEntry { FullPath = @"C:\Users\vl\Desktop\readme.txt", Name = "readme.txt", IsDirectory = false }
        };

        var suggestions = AddressSuggester.Suggest(@"C:\Us", history, children);

        Assert.Equal(
            new[] { @"C:\Users\vl\Documents", @"C:\Users\vl\Desktop", @"C:\Users\vl\Downloads", @"C:\Users" },
            suggestions.ToArray());
    }

    [Fact]
    public void Suggester_RespectsMaxResults_AndHandlesEmptyInput()
    {
        var history = new[] { @"C:\A", @"C:\B", @"C:\C", @"C:\D" };

        var top = AddressSuggester.Suggest("", history, null, maxResults: 2);
        Assert.Equal(new[] { @"C:\A", @"C:\B" }, top.ToArray());

        var limited = AddressSuggester.Suggest(@"C:\", history, null, maxResults: 3);
        Assert.Equal(new[] { @"C:\A", @"C:\B", @"C:\C" }, limited.ToArray());
    }

    [Fact]
    public void Suggester_DeduplicatesCaseInsensitively()
    {
        var history = new[] { @"C:\Users", @"c:\users" };
        var children = new[] { new FileEntry { FullPath = @"C:\Users", Name = "Users", IsDirectory = true } };

        var suggestions = AddressSuggester.Suggest(@"C:\U", history, children);
        Assert.Single(suggestions);
    }

    [Fact]
    public void ShellLocationResolver_ResolvesAliasesAndEnvironmentVariables()
    {
        var aliases = new Dictionary<string, Location>(StringComparer.OrdinalIgnoreCase)
        {
            ["shell:downloads"] = Location.FromPath(@"C:\Users\u\Downloads"),
            ["shell:recyclebinfolder"] = Location.RecycleBin
        };
        var resolver = new ShellLocationResolver(aliases, s => s.Replace("%USERPROFILE%", @"C:\Users\u"));

        Assert.True(resolver.TryResolve("shell:Downloads", out var downloads, out _));
        Assert.Equal(@"C:\Users\u\Downloads", downloads.Path);

        Assert.True(resolver.TryResolve("shell:RecycleBinFolder", out var recycle, out _));
        Assert.Equal(LocationKind.RecycleBin, recycle.Kind);

        Assert.True(resolver.TryResolve("\"%USERPROFILE%\\Docs\"", out var docs, out _));
        Assert.Equal(@"C:\Users\u\Docs", docs.Path);

        Assert.False(resolver.TryResolve("shell:UnknownPlace", out _, out var unknownError));
        Assert.Contains("не поддерживается", unknownError);

        Assert.False(resolver.TryResolve("%UNKNOWN_VAR%\\x", out _, out var envError));
        Assert.Contains("переменную", envError);

        Assert.False(resolver.TryResolve("   ", out _, out var emptyError));
        Assert.Contains("Введите путь", emptyError);
    }
}

public class PathAndErrorTests
{
    [Fact]
    public void Normalize_HandlesSlashesTrailingSeparatorsAndDriveRoots()
    {
        Assert.Equal(@"c:\users\x", PathUtil.Normalize(@"c:/users//x/"));
        Assert.Equal(@"C:\", PathUtil.Normalize("C:"));
        Assert.Equal(@"C:\", PathUtil.Normalize(@"C:\"));
        Assert.Throws<FileSystemException>(() => PathUtil.Normalize("  "));
    }

    [Fact]
    public void GetParent_AndGetDisplayName_HandleRoots()
    {
        Assert.Equal(@"C:\Users", PathUtil.GetParent(@"C:\Users\x"));
        Assert.Equal(@"C:\", PathUtil.GetParent(@"C:\Users"));
        Assert.Null(PathUtil.GetParent(@"C:\"));
        Assert.Equal(@"C:\Users\x", PathUtil.GetParent(@"C:\Users\x\y"));
        Assert.Equal("Локальный диск (C:)", PathUtil.GetDisplayName(@"C:\"));
        Assert.Equal("x", PathUtil.GetDisplayName(@"C:\Users\x"));
    }

    [Fact]
    public void SubPathChecks_RespectSegmentBoundaries()
    {
        Assert.True(PathUtil.IsSubPathOf(@"C:\Foo\Bar", @"C:\Foo"));
        Assert.False(PathUtil.IsSubPathOf(@"C:\Foobar", @"C:\Foo"));
        Assert.False(PathUtil.IsSubPathOf(@"C:\Foo", @"C:\Foo"));
        Assert.True(PathUtil.IsSameOrSubPathOf(@"C:\Foo", @"C:\Foo"));
        Assert.True(PathUtil.IsSameOrSubPathOf(@"C:\Foo\Bar", @"C:\Foo"));
        Assert.True(PathUtil.IsSubPathOf(@"C:\Foo\Bar", @"C:\"));
        Assert.True(PathUtil.PathEquals(@"C:\Foo\", @"c:\foo"));
    }

    [Theory]
    [InlineData("report.txt", true)]
    [InlineData("Мой документ (1).pdf", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a*b", false)]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("name.", false)]
    [InlineData("name ", false)]
    public void IsValidFileName_ValidatesWindowsRules(string name, bool expected)
    {
        Assert.Equal(expected, PathUtil.IsValidFileName(name, out _));
    }

    [Fact]
    public void IsValidFileName_RejectsTooLongNames()
    {
        Assert.False(PathUtil.IsValidFileName(new string('a', 256), out var error));
        Assert.Contains("255", error);
    }

    [Fact]
    public void MakeUniqueName_AppendsCounter()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\D\a.txt", @"C:\D\a (1).txt", @"C:\D\Docs" };
        bool Exists(string path) => existing.Contains(path);

        Assert.Equal("a (2).txt", PathUtil.MakeUniqueName(@"C:\D", "a.txt", Exists));
        Assert.Equal("Docs (1)", PathUtil.MakeUniqueName(@"C:\D", "Docs", Exists, isDirectory: true));
        Assert.Equal("b.txt", PathUtil.MakeUniqueName(@"C:\D", "b.txt", Exists));
    }

    [Theory]
    [InlineData(0, "0 байт")]
    [InlineData(1, "1 байт")]
    [InlineData(2, "2 байта")]
    [InlineData(5, "5 байт")]
    [InlineData(1024, "1 КБ")]
    [InlineData(1536, "1,5 КБ")]
    [InlineData(10240, "10 КБ")]
    [InlineData(1048576, "1 МБ")]
    [InlineData(1234567, "1,2 МБ")]
    [InlineData(5368709120, "5 ГБ")]
    public void FormatSize_UsesRussianUnits(long bytes, string expected)
    {
        Assert.Equal(expected, Formatting.FormatSize(bytes));
    }

    [Theory]
    [InlineData(1, "элемент")]
    [InlineData(2, "элемента")]
    [InlineData(5, "элементов")]
    [InlineData(11, "элементов")]
    [InlineData(21, "элемент")]
    [InlineData(112, "элементов")]
    public void Plural_FollowsRussianRules(long count, string expected)
    {
        Assert.Equal(expected, Formatting.Plural(count, "элемент", "элемента", "элементов"));
    }

    [Fact]
    public void FileErrorMapper_MapsStandardExceptions()
    {
        var access = FileErrorMapper.Map(new UnauthorizedAccessException("denied"), @"C:\Secret");
        Assert.Equal(FileSystemErrorKind.AccessDenied, access.Kind);
        Assert.Contains("Нет доступа", access.UserMessage);
        Assert.Contains(@"C:\Secret", access.UserMessage);

        var tooLong = FileErrorMapper.Map(new PathTooLongException("long"), @"C:\x");
        Assert.Equal(FileSystemErrorKind.PathTooLong, tooLong.Kind);
        Assert.Contains("Слишком длинный путь", tooLong.UserMessage);

        var notFound = FileErrorMapper.Map(new FileNotFoundException("missing"), @"C:\x");
        Assert.Equal(FileSystemErrorKind.NotFound, notFound.Kind);
        Assert.Contains("не найден", notFound.UserMessage);
    }

    [Theory]
    [InlineData(0x80070005, FileSystemErrorKind.AccessDenied, "Нет доступа")]
    [InlineData(0x80070002, FileSystemErrorKind.NotFound, "не найден")]
    [InlineData(0x80070020, FileSystemErrorKind.FileInUse, "используется другой программой")]
    [InlineData(0x80070021, FileSystemErrorKind.FileInUse, "используется другой программой")]
    [InlineData(0x80070070, FileSystemErrorKind.NoSpace, "Недостаточно места")]
    [InlineData(0x80070027, FileSystemErrorKind.NoSpace, "Недостаточно места")]
    [InlineData(0x80070035, FileSystemErrorKind.NetworkUnavailable, "Сетевой ресурс")]
    [InlineData(0x800704CF, FileSystemErrorKind.NetworkUnavailable, "Сетевой ресурс")]
    [InlineData(0x80070050, FileSystemErrorKind.AlreadyExists, "уже существует")]
    [InlineData(0x800700CE, FileSystemErrorKind.PathTooLong, "Слишком длинный путь")]
    [InlineData(0x80070091, FileSystemErrorKind.DirectoryNotEmpty, "не пуста")]
    public void FileErrorMapper_MapsIoHResults(uint hresult, FileSystemErrorKind expectedKind, string expectedText)
    {
        var mapped = FileErrorMapper.Map(new IOException("io", unchecked((int)hresult)), @"C:\Data\x");
        Assert.Equal(expectedKind, mapped.Kind);
        Assert.Contains(expectedText, mapped.UserMessage);
    }

    [Fact]
    public void FileErrorMapper_PassesThroughFileSystemException_AndRethrowsCancellation()
    {
        var original = new FileSystemException(FileSystemErrorKind.NoSpace, @"C:\x", "Своё сообщение");
        Assert.Same(original, FileErrorMapper.Map(original));
        Assert.Throws<OperationCanceledException>(() => FileErrorMapper.Map(new OperationCanceledException()));
    }

    [Fact]
    public void ToExtendedPath_HandlesLocalAndUncPaths()
    {
        Assert.Equal(@"\\?\C:\a\b", PathUtil.ToExtendedPath(@"C:\a\b"));
        Assert.Equal(@"\\?\UNC\server\share\x", PathUtil.ToExtendedPath(@"\\server\share\x"));
        Assert.Equal(@"\\?\C:\a", PathUtil.ToExtendedPath(@"\\?\C:\a"));
    }
}

public class HashingAndComparisonTests
{
    [Fact]
    public async Task Sha256_KnownVectors()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\abc.txt", "abc");
        fs.AddFile(@"C:\Data\empty.bin", Array.Empty<byte>());

        var progress = new List<long>();
        var hash = await FileHasher.ComputeSha256Async(fs, @"C:\Data\abc.txt", new SynchronousProgress(progress.Add));

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
        Assert.Equal(new long[] { 3 }, progress);

        var emptyHash = await FileHasher.ComputeSha256Async(fs, @"C:\Data\empty.bin");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", emptyHash);
    }

    [Fact]
    public async Task FolderComparer_ReportsSameDifferentAndOnlyEntries()
    {
        var fs = new FakeFileSystem();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        fs.AddFile(@"C:\Left\same.txt", "same", t0);
        fs.AddFile(@"C:\Right\same.txt", "same", t0);
        fs.AddFile(@"C:\Left\diff-size.txt", "a", t0);
        fs.AddFile(@"C:\Right\diff-size.txt", "aa", t0);
        fs.AddFile(@"C:\Left\diff-time.txt", "x", t0);
        fs.AddFile(@"C:\Right\diff-time.txt", "x", t0.AddMinutes(10));
        fs.AddFile(@"C:\Left\left-only.txt", "left", t0);
        fs.AddFile(@"C:\Right\right-only.txt", "right", t0);

        var comparer = new FolderComparer(fs);
        var result = await comparer.CompareAsync(@"C:\Left", @"C:\Right");

        Assert.Equal(4, result.LeftFileCount);
        Assert.Equal(4, result.RightFileCount);
        Assert.Equal(10, result.LeftTotalSize);
        Assert.Equal(12, result.RightTotalSize);
        Assert.Equal(1, result.SameCount);
        Assert.Equal(2, result.DifferentCount);
        Assert.Equal(1, result.OnlyLeftCount);
        Assert.Equal(1, result.OnlyRightCount);

        var byPath = result.Entries.Where(e => !e.IsDirectory).ToDictionary(e => e.RelativePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(FolderCompareStatus.Same, byPath["same.txt"].Status);
        Assert.Equal(FolderCompareStatus.DifferentSize, byPath["diff-size.txt"].Status);
        Assert.Equal(FolderCompareStatus.DifferentTime, byPath["diff-time.txt"].Status);
        Assert.Equal(FolderCompareStatus.OnlyInLeft, byPath["left-only.txt"].Status);
        Assert.Equal(FolderCompareStatus.OnlyInRight, byPath["right-only.txt"].Status);
    }

    [Fact]
    public async Task FolderComparer_HashComparison_DetectsDifferentContentWithSameSize()
    {
        var fs = new FakeFileSystem();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        fs.AddFile(@"C:\Left\data.bin", "abc", t0);
        fs.AddFile(@"C:\Right\data.bin", "abd", t0);

        var comparer = new FolderComparer(fs);
        var byMeta = await comparer.CompareAsync(@"C:\Left", @"C:\Right", new FolderCompareOptions(CompareContentByHash: false));
        Assert.Equal(FolderCompareStatus.Same, Assert.Single(byMeta.Entries, e => !e.IsDirectory).Status);

        var byHash = await comparer.CompareAsync(@"C:\Left", @"C:\Right", new FolderCompareOptions(CompareContentByHash: true));
        Assert.Equal(FolderCompareStatus.DifferentContent, Assert.Single(byHash.Entries, e => !e.IsDirectory).Status);
        Assert.Equal(1, byHash.DifferentCount);
    }

    [Fact]
    public async Task FolderComparer_RecursiveAndHiddenOptions()
    {
        var fs = new FakeFileSystem();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        fs.AddFile(@"C:\Left\top.txt", "1", t0);
        fs.AddFile(@"C:\Left\Sub\inner.txt", "22", t0);
        fs.AddFile(@"C:\Left\hidden.txt", "333", t0, FileAttributesFlags.Hidden);
        fs.AddDirectory(@"C:\Right");

        var comparer = new FolderComparer(fs);

        var recursive = await comparer.CompareAsync(@"C:\Left", @"C:\Right");
        Assert.Equal(3, recursive.LeftFileCount);
        Assert.Contains(recursive.Entries, e => e.RelativePath == @"Sub\inner.txt" && e.Status == FolderCompareStatus.OnlyInLeft);
        Assert.Contains(recursive.Entries, e => e.RelativePath == "Sub" && e.IsDirectory && e.Status == FolderCompareStatus.OnlyInLeft);

        var flat = await comparer.CompareAsync(@"C:\Left", @"C:\Right", new FolderCompareOptions(Recursive: false));
        Assert.Equal(2, flat.LeftFileCount);
        Assert.DoesNotContain(flat.Entries, e => e.RelativePath.Contains("inner.txt"));

        var noHidden = await comparer.CompareAsync(@"C:\Left", @"C:\Right", new FolderCompareOptions(IncludeHidden: false));
        Assert.Equal(2, noHidden.LeftFileCount);
        Assert.DoesNotContain(noHidden.Entries, e => e.RelativePath == "hidden.txt");
    }

    [Fact]
    public async Task FolderComparer_MissingFolder_ThrowsFileSystemException()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        var comparer = new FolderComparer(fs);

        var ex = await Assert.ThrowsAsync<FileSystemException>(() => comparer.CompareAsync(@"C:\Left", @"C:\Missing"));
        Assert.Equal(FileSystemErrorKind.NotFound, ex.Kind);
    }

    private sealed class SynchronousProgress : IProgress<long>
    {
        private readonly Action<long> _report;

        public SynchronousProgress(Action<long> report)
        {
            _report = report;
        }

        public void Report(long value) => _report(value);
    }
}
