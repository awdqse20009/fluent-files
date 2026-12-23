using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Services;

public sealed record FolderCompareOptions(
    bool Recursive = true,
    bool CompareContentByHash = false,
    bool IncludeHidden = true,
    TimeSpan? ModifiedTolerance = null);

public enum FolderCompareStatus
{
    OnlyInLeft,
    OnlyInRight,
    Same,
    DifferentSize,
    DifferentTime,
    DifferentContent
}

public sealed record FolderCompareEntry(
    string RelativePath,
    FolderCompareStatus Status,
    bool IsDirectory,
    long LeftSize,
    long RightSize,
    DateTime LeftModified,
    DateTime RightModified);

public sealed record FolderCompareResult(
    IReadOnlyList<FolderCompareEntry> Entries,
    int LeftFileCount,
    long LeftTotalSize,
    int RightFileCount,
    long RightTotalSize,
    int SameCount,
    int DifferentCount,
    int OnlyLeftCount,
    int OnlyRightCount);

/// <summary>Сравнение двух папок по относительным путям: размер, время изменения и (опционально) SHA-256.</summary>
public sealed class FolderComparer
{
    private readonly IFileSystem _fs;

    public FolderComparer(IFileSystem fileSystem)
    {
        _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    public async Task<FolderCompareResult> CompareAsync(
        string leftRoot,
        string rightRoot,
        FolderCompareOptions? options = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new FolderCompareOptions();
        leftRoot = PathUtil.Normalize(leftRoot);
        rightRoot = PathUtil.Normalize(rightRoot);

        if (!_fs.DirectoryExists(leftRoot))
        {
            throw new FileSystemException(FileSystemErrorKind.NotFound, leftRoot);
        }

        if (!_fs.DirectoryExists(rightRoot))
        {
            throw new FileSystemException(FileSystemErrorKind.NotFound, rightRoot);
        }

        var leftFiles = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        var rightFiles = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        var leftDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rightDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await ScanSideAsync(leftRoot, leftRoot, leftFiles, leftDirs, options, cancellationToken).ConfigureAwait(false);
        await ScanSideAsync(rightRoot, rightRoot, rightFiles, rightDirs, options, cancellationToken).ConfigureAwait(false);

        var tolerance = options.ModifiedTolerance ?? TimeSpan.FromSeconds(2);
        var entries = new List<FolderCompareEntry>();
        var processed = 0;

        var allFilePaths = leftFiles.Keys.Union(rightFiles.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        foreach (var relativePath in allFilePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var inLeft = leftFiles.TryGetValue(relativePath, out var left);
            var inRight = rightFiles.TryGetValue(relativePath, out var right);

            FolderCompareStatus status;
            if (inLeft && !inRight)
            {
                status = FolderCompareStatus.OnlyInLeft;
            }
            else if (!inLeft && inRight)
            {
                status = FolderCompareStatus.OnlyInRight;
            }
            else if (left!.Size != right!.Size)
            {
                status = FolderCompareStatus.DifferentSize;
            }
            else if (options.CompareContentByHash)
            {
                var leftHash = await FileHasher.ComputeSha256Async(_fs, left.FullPath, null, cancellationToken).ConfigureAwait(false);
                var rightHash = await FileHasher.ComputeSha256Async(_fs, right!.FullPath, null, cancellationToken).ConfigureAwait(false);
                status = string.Equals(leftHash, rightHash, StringComparison.Ordinal)
                    ? ((left.Modified - right.Modified).Duration() > tolerance ? FolderCompareStatus.DifferentTime : FolderCompareStatus.Same)
                    : FolderCompareStatus.DifferentContent;
            }
            else
            {
                status = (left.Modified - right!.Modified).Duration() > tolerance
                    ? FolderCompareStatus.DifferentTime
                    : FolderCompareStatus.Same;
            }

            entries.Add(new FolderCompareEntry(
                relativePath,
                status,
                IsDirectory: false,
                left?.Size ?? 0,
                right?.Size ?? 0,
                left?.Modified ?? DateTime.MinValue,
                right?.Modified ?? DateTime.MinValue));

            processed++;
            progress?.Report(processed);
        }

        foreach (var relativePath in leftDirs.Except(rightDirs, StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            entries.Add(new FolderCompareEntry(relativePath, FolderCompareStatus.OnlyInLeft, true, 0, 0, DateTime.MinValue, DateTime.MinValue));
        }

        foreach (var relativePath in rightDirs.Except(leftDirs, StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            entries.Add(new FolderCompareEntry(relativePath, FolderCompareStatus.OnlyInRight, true, 0, 0, DateTime.MinValue, DateTime.MinValue));
        }

        var same = entries.Count(e => !e.IsDirectory && e.Status == FolderCompareStatus.Same);
        var different = entries.Count(e => !e.IsDirectory && e.Status is FolderCompareStatus.DifferentSize
            or FolderCompareStatus.DifferentTime or FolderCompareStatus.DifferentContent);
        var onlyLeft = entries.Count(e => !e.IsDirectory && e.Status == FolderCompareStatus.OnlyInLeft);
        var onlyRight = entries.Count(e => !e.IsDirectory && e.Status == FolderCompareStatus.OnlyInRight);

        return new FolderCompareResult(
            entries,
            leftFiles.Count,
            leftFiles.Values.Sum(f => f.Size),
            rightFiles.Count,
            rightFiles.Values.Sum(f => f.Size),
            same,
            different,
            onlyLeft,
            onlyRight);
    }

    private async Task ScanSideAsync(
        string topRoot,
        string currentDirectory,
        Dictionary<string, FileEntry> files,
        HashSet<string> dirs,
        FolderCompareOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<FileEntry> children;
        try
        {
            children = await _fs.ListAsync(currentDirectory, cancellationToken).ConfigureAwait(false);
        }
        catch (FileSystemException ex) when (ex.Kind == FileSystemErrorKind.AccessDenied)
        {
            throw new FileSystemException(
                FileSystemErrorKind.AccessDenied,
                currentDirectory,
                $"Нет доступа к папке «{currentDirectory}». Сравнение остановлено.",
                ex);
        }

        foreach (var child in children)
        {
            if (!options.IncludeHidden && child.IsHidden)
            {
                continue;
            }

            var relativePath = PathUtil.GetRelativePath(topRoot, child.FullPath);
            if (child.IsDirectory)
            {
                dirs.Add(relativePath);
                if (options.Recursive)
                {
                    await ScanSideAsync(topRoot, child.FullPath, files, dirs, options, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                files[relativePath] = child;
            }
        }
    }
}
