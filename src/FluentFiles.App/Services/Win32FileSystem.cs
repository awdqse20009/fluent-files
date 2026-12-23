using System.IO.Enumeration;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;
using Microsoft.VisualBasic.FileIO;

namespace FluentFiles.App.Services;

/// <summary>Реализация IFileSystem поверх System.IO с расширенными путями, SHFileOperation (корзина) и асинхронным перечислением.</summary>
public sealed class Win32FileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public FileEntry? GetEntry(string path)
    {
        try
        {
            var full = PathUtil.Normalize(path);
            var attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                var directory = new DirectoryInfo(full);
                if (!directory.Exists)
                {
                    return null;
                }

                return new FileEntry
                {
                    FullPath = full,
                    Name = PathUtil.GetName(full),
                    IsDirectory = true,
                    Modified = directory.LastWriteTime,
                    Created = directory.CreationTime,
                    Attributes = ConvertAttributes(attributes)
                };
            }

            var file = new FileInfo(full);
            if (!file.Exists)
            {
                return null;
            }

            return new FileEntry
            {
                FullPath = full,
                Name = file.Name,
                IsDirectory = false,
                Size = file.Length,
                Modified = file.LastWriteTime,
                Created = file.CreationTime,
                Attributes = ConvertAttributes(attributes)
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public Task<IReadOnlyList<FileEntry>> ListAsync(string directory, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Enumerate(directory, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<FileEntry> Enumerate(string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var full = PathUtil.Normalize(directory);

        if (!Directory.Exists(full))
        {
            throw new FileSystemException(FileSystemErrorKind.NotFound, full);
        }

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
            BufferSize = 16 * 1024
        };

        var result = new List<FileEntry>(64);

        try
        {
            var enumerable = new FileSystemEnumerable<FileEntry>(
                full,
                (ref FileSystemEntry entry) =>
                {
                    var isDirectory = entry.IsDirectory;
                    return new FileEntry
                    {
                        FullPath = entry.ToFullPath(),
                        Name = entry.FileName.ToString(),
                        IsDirectory = isDirectory,
                        Size = isDirectory ? 0 : entry.Length,
                        Modified = entry.LastWriteTimeUtc.LocalDateTime,
                        Created = entry.CreationTimeUtc.LocalDateTime,
                        Attributes = ConvertAttributes(entry.Attributes)
                    };
                },
                options);

            foreach (var item in enumerable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(item);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            throw FileErrorMapper.Map(ex, full);
        }

        return result;
    }

    public IReadOnlyList<DriveEntry> GetDrives()
    {
        var result = new List<DriveEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var ready = false;
            var label = string.Empty;
            var format = string.Empty;
            long total = 0;
            long free = 0;
            try
            {
                ready = drive.IsReady;
                if (ready)
                {
                    label = drive.VolumeLabel;
                    format = drive.DriveFormat;
                    total = drive.TotalSize;
                    free = drive.AvailableFreeSpace;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ready = false;
            }

            result.Add(new DriveEntry(
                drive.RootDirectory.FullName,
                label,
                format,
                ConvertDriveType(drive.DriveType),
                total,
                free,
                ready));
        }

        return result;
    }

    public long GetFreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(PathUtil.Normalize(path));
            if (string.IsNullOrEmpty(root))
            {
                return 0;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public Stream OpenRead(string path)
    {
        try
        {
            return new FileStream(
                PathUtil.ToExtendedPath(path),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public Stream CreateFile(string path)
    {
        try
        {
            return new FileStream(
                PathUtil.ToExtendedPath(path),
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void CreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(PathUtil.ToExtendedPath(path));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void DeleteFile(string path)
    {
        try
        {
            var full = PathUtil.Normalize(path);
            var attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(full, attributes & ~FileAttributes.ReadOnly);
            }

            File.Delete(PathUtil.ToExtendedPath(full));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        try
        {
            Directory.Delete(PathUtil.ToExtendedPath(path), recursive);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        try
        {
            File.Move(PathUtil.ToExtendedPath(sourcePath), PathUtil.ToExtendedPath(destinationPath), overwrite);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, sourcePath);
        }
    }

    public void MoveDirectory(string sourcePath, string destinationPath)
    {
        try
        {
            Directory.Move(PathUtil.ToExtendedPath(sourcePath), PathUtil.ToExtendedPath(destinationPath));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, sourcePath);
        }
    }

    public void MoveToRecycleBin(string path)
    {
        try
        {
            var full = PathUtil.Normalize(path);
            if (Directory.Exists(full))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                    full,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin,
                    UICancelOption.ThrowException);
            }
            else if (File.Exists(full))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    full,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin,
                    UICancelOption.ThrowException);
            }
            else
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, full);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileSystemException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void SetAttributes(string path, FileAttributesFlags attributes)
    {
        try
        {
            File.SetAttributes(PathUtil.ToExtendedPath(path), ConvertAttributes(attributes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public void SetLastWriteTime(string path, DateTime lastWriteTime)
    {
        try
        {
            File.SetLastWriteTime(PathUtil.ToExtendedPath(path), lastWriteTime);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw FileErrorMapper.Map(ex, path);
        }
    }

    public bool IsSameVolume(string path1, string path2)
    {
        try
        {
            var root1 = Path.GetPathRoot(PathUtil.Normalize(path1));
            var root2 = Path.GetPathRoot(PathUtil.Normalize(path2));
            return string.Equals(root1, root2, StringComparison.OrdinalIgnoreCase);
        }
        catch (FileSystemException)
        {
            return false;
        }
    }

    public string GetTempPath() => Path.GetTempPath();

    private static FileAttributesFlags ConvertAttributes(FileAttributes attributes)
    {
        var result = FileAttributesFlags.None;
        if ((attributes & FileAttributes.ReadOnly) != 0) result |= FileAttributesFlags.ReadOnly;
        if ((attributes & FileAttributes.Hidden) != 0) result |= FileAttributesFlags.Hidden;
        if ((attributes & FileAttributes.System) != 0) result |= FileAttributesFlags.System;
        if ((attributes & FileAttributes.Directory) != 0) result |= FileAttributesFlags.Directory;
        if ((attributes & FileAttributes.Archive) != 0) result |= FileAttributesFlags.Archive;
        if ((attributes & FileAttributes.Temporary) != 0) result |= FileAttributesFlags.Temporary;
        if ((attributes & FileAttributes.SparseFile) != 0) result |= FileAttributesFlags.SparseFile;
        if ((attributes & FileAttributes.ReparsePoint) != 0) result |= FileAttributesFlags.ReparsePoint;
        if ((attributes & FileAttributes.Compressed) != 0) result |= FileAttributesFlags.Compressed;
        if ((attributes & FileAttributes.Offline) != 0) result |= FileAttributesFlags.Offline;
        if ((attributes & FileAttributes.Encrypted) != 0) result |= FileAttributesFlags.Encrypted;
        return result;
    }

    private static FileAttributes ConvertAttributes(FileAttributesFlags attributes)
    {
        var result = (FileAttributes)0;
        if ((attributes & FileAttributesFlags.ReadOnly) != 0) result |= FileAttributes.ReadOnly;
        if ((attributes & FileAttributesFlags.Hidden) != 0) result |= FileAttributes.Hidden;
        if ((attributes & FileAttributesFlags.System) != 0) result |= FileAttributes.System;
        if ((attributes & FileAttributesFlags.Directory) != 0) result |= FileAttributes.Directory;
        if ((attributes & FileAttributesFlags.Archive) != 0) result |= FileAttributes.Archive;
        if ((attributes & FileAttributesFlags.Temporary) != 0) result |= FileAttributes.Temporary;
        if ((attributes & FileAttributesFlags.SparseFile) != 0) result |= FileAttributes.SparseFile;
        if ((attributes & FileAttributesFlags.ReparsePoint) != 0) result |= FileAttributes.ReparsePoint;
        if ((attributes & FileAttributesFlags.Compressed) != 0) result |= FileAttributes.Compressed;
        if ((attributes & FileAttributesFlags.Offline) != 0) result |= FileAttributes.Offline;
        if ((attributes & FileAttributesFlags.Encrypted) != 0) result |= FileAttributes.Encrypted;
        return result == 0 ? FileAttributes.Normal : result;
    }

    private static DriveKind ConvertDriveType(DriveType type) => type switch
    {
        DriveType.Fixed => DriveKind.Fixed,
        DriveType.Removable => DriveKind.Removable,
        DriveType.Network => DriveKind.Network,
        DriveType.CDRom => DriveKind.CdRom,
        DriveType.Ram => DriveKind.Ram,
        DriveType.NoRootDirectory => DriveKind.NoRootDirectory,
        _ => DriveKind.Unknown
    };
}
