using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Tests;

/// <summary>Имитация файловой системы в памяти для детерминированных тестов логики.</summary>
public sealed class FakeFileSystem : IFileSystem
{
    private sealed class Node
    {
        public bool IsDirectory;
        public byte[] Data = Array.Empty<byte>();
        public DateTime Modified = new(2026, 1, 1, 12, 0, 0);
        public DateTime Created = new(2026, 1, 1, 12, 0, 0);
        public FileAttributesFlags Attributes;
    }

    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public FakeFileSystem()
    {
        AddDirectory(@"C:\");
        AddDirectory(@"D:\");
    }

    public List<string> RecycleBin { get; } = new();

    public Func<string, Exception?>? OpenReadFailure { get; set; }

    public Func<string, Exception?>? CreateFileFailure { get; set; }

    public Func<string, Exception?>? DeleteFailure { get; set; }

    public Func<string, Exception?>? MoveFailure { get; set; }

    public Func<string, Exception?>? ListFailure { get; set; }

    public Func<string, Stream?>? OpenReadStreamFactory { get; set; }

    public long FreeSpace { get; set; } = 10L * 1024 * 1024 * 1024;

    public static string Norm(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        if (p.Length == 2 && p[1] == ':')
        {
            p += "\\";
        }

        var root = RootOf(p);
        if (p.Length > root.Length)
        {
            p = p.TrimEnd('\\');
        }

        return p;
    }

    public void AddDirectory(string path, FileAttributesFlags attributes = FileAttributesFlags.None, DateTime? modified = null)
    {
        path = Norm(path);
        lock (_gate)
        {
            EnsureAncestors(path);
            _nodes[path] = new Node
            {
                IsDirectory = true,
                Attributes = attributes | FileAttributesFlags.Directory,
                Modified = modified ?? new DateTime(2026, 1, 1, 12, 0, 0)
            };
        }
    }

    public void AddFile(string path, string content, DateTime? modified = null, FileAttributesFlags attributes = FileAttributesFlags.None)
        => AddFile(path, System.Text.Encoding.UTF8.GetBytes(content), modified, attributes);

    public void AddFile(string path, byte[] content, DateTime? modified = null, FileAttributesFlags attributes = FileAttributesFlags.None)
    {
        path = Norm(path);
        lock (_gate)
        {
            EnsureAncestors(path);
            _nodes[path] = new Node
            {
                IsDirectory = false,
                Data = content.ToArray(),
                Attributes = attributes,
                Modified = modified ?? new DateTime(2026, 1, 1, 12, 0, 0)
            };
        }
    }

    public byte[] GetBytes(string path)
    {
        lock (_gate)
        {
            return _nodes[Norm(path)].Data.ToArray();
        }
    }

    public string GetText(string path) => System.Text.Encoding.UTF8.GetString(GetBytes(path));

    public bool Exists(string path)
    {
        lock (_gate)
        {
            return _nodes.ContainsKey(Norm(path));
        }
    }

    public IReadOnlyList<string> AllPaths
    {
        get
        {
            lock (_gate)
            {
                return _nodes.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    public bool FileExists(string path)
    {
        lock (_gate)
        {
            return _nodes.TryGetValue(Norm(path), out var node) && !node.IsDirectory;
        }
    }

    public bool DirectoryExists(string path)
    {
        lock (_gate)
        {
            return _nodes.TryGetValue(Norm(path), out var node) && node.IsDirectory;
        }
    }

    public FileEntry? GetEntry(string path)
    {
        var normalized = Norm(path);
        lock (_gate)
        {
            if (!_nodes.TryGetValue(normalized, out var node))
            {
                return null;
            }

            return new FileEntry
            {
                FullPath = normalized,
                Name = ParentOf(normalized) == null ? normalized : PathUtil.GetName(normalized),
                IsDirectory = node.IsDirectory,
                Size = node.IsDirectory ? 0 : node.Data.Length,
                Modified = node.Modified,
                Created = node.Created,
                Attributes = node.Attributes
            };
        }
    }

    public Task<IReadOnlyList<FileEntry>> ListAsync(string directory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Norm(directory);
        if (ListFailure?.Invoke(normalized) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue(normalized, out var node))
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            if (!node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            var children = _nodes
                .Where(kv => ParentOf(kv.Key) is { } parent && string.Equals(parent, normalized, StringComparison.OrdinalIgnoreCase))
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new FileEntry
                {
                    FullPath = kv.Key,
                    Name = PathUtil.GetName(kv.Key),
                    IsDirectory = kv.Value.IsDirectory,
                    Size = kv.Value.IsDirectory ? 0 : kv.Value.Data.Length,
                    Modified = kv.Value.Modified,
                    Created = kv.Value.Created,
                    Attributes = kv.Value.Attributes
                })
                .ToList();

            return Task.FromResult<IReadOnlyList<FileEntry>>(children);
        }
    }

    public IReadOnlyList<DriveEntry> GetDrives() => new[]
    {
        new DriveEntry(@"C:\", "System", "NTFS", DriveKind.Fixed, 500L * 1024 * 1024 * 1024, FreeSpace, true),
        new DriveEntry(@"D:\", "Data", "NTFS", DriveKind.Fixed, 1000L * 1024 * 1024 * 1024, FreeSpace, true)
    };

    public long GetFreeSpace(string path) => FreeSpace;

    public Stream OpenRead(string path)
    {
        var normalized = Norm(path);
        if (OpenReadFailure?.Invoke(normalized) is { } failure)
        {
            throw failure;
        }

        byte[] data;
        lock (_gate)
        {
            if (!_nodes.TryGetValue(normalized, out var node))
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            if (node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.AccessDenied, normalized);
            }

            data = node.Data;
        }

        var custom = OpenReadStreamFactory?.Invoke(normalized);
        return custom ?? new MemoryStream(data, writable: false);
    }

    public Stream CreateFile(string path)
    {
        var normalized = Norm(path);
        if (CreateFileFailure?.Invoke(normalized) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            EnsureAncestors(normalized);
            if (_nodes.TryGetValue(normalized, out var existing) && existing.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.AccessDenied, normalized);
            }

            _nodes[normalized] = new Node { IsDirectory = false };
        }

        return new CommitStream(bytes =>
        {
            lock (_gate)
            {
                if (_nodes.TryGetValue(normalized, out var node))
                {
                    node.Data = bytes;
                }
            }
        });
    }

    public void CreateDirectory(string path)
    {
        var normalized = Norm(path);
        lock (_gate)
        {
            if (_nodes.TryGetValue(normalized, out var existing))
            {
                if (existing.IsDirectory)
                {
                    return;
                }

                throw new FileSystemException(FileSystemErrorKind.AlreadyExists, normalized);
            }

            EnsureAncestors(normalized);
            _nodes[normalized] = new Node { IsDirectory = true, Attributes = FileAttributesFlags.Directory };
        }
    }

    public void DeleteFile(string path)
    {
        var normalized = Norm(path);
        if (DeleteFailure?.Invoke(normalized) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue(normalized, out var node))
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            if (node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.AccessDenied, normalized);
            }

            _nodes.Remove(normalized);
        }
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        var normalized = Norm(path);
        if (DeleteFailure?.Invoke(normalized) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue(normalized, out var node) || !node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            var prefix = normalized.EndsWith('\\') ? normalized : normalized + "\\";
            var descendants = _nodes.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (descendants.Count > 0 && !recursive)
            {
                throw new FileSystemException(FileSystemErrorKind.DirectoryNotEmpty, normalized);
            }

            foreach (var key in descendants)
            {
                _nodes.Remove(key);
            }

            _nodes.Remove(normalized);
        }
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        var source = Norm(sourcePath);
        var destination = Norm(destinationPath);
        if (MoveFailure?.Invoke(source) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue(source, out var node) || node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, source);
            }

            if (!IsSameVolume(source, destination))
            {
                throw new FileSystemException(FileSystemErrorKind.NotSupported, source, "Перемещение между томами должно выполняться через копирование.");
            }

            if (_nodes.TryGetValue(destination, out var existing))
            {
                if (existing.IsDirectory || !overwrite)
                {
                    throw new FileSystemException(FileSystemErrorKind.AlreadyExists, destination);
                }

                _nodes.Remove(destination);
            }

            EnsureAncestors(destination);
            _nodes.Remove(source);
            _nodes[destination] = node;
        }
    }

    public void MoveDirectory(string sourcePath, string destinationPath)
    {
        var source = Norm(sourcePath);
        var destination = Norm(destinationPath);
        if (MoveFailure?.Invoke(source) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue(source, out var node) || !node.IsDirectory)
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, source);
            }

            if (!IsSameVolume(source, destination))
            {
                throw new FileSystemException(FileSystemErrorKind.NotSupported, source, "Перемещение между томами должно выполняться через копирование.");
            }

            if (_nodes.ContainsKey(destination))
            {
                throw new FileSystemException(FileSystemErrorKind.AlreadyExists, destination);
            }

            var destinationPrefix = destination.EndsWith('\\') ? destination : destination + "\\";
            if (destinationPrefix.StartsWith(source.EndsWith('\\') ? source : source + "\\", StringComparison.OrdinalIgnoreCase))
            {
                throw new FileSystemException(FileSystemErrorKind.InvalidName, destination, "Нельзя переместить папку внутрь себя.");
            }

            EnsureAncestors(destination);
            var sourcePrefix = source.EndsWith('\\') ? source : source + "\\";
            var moved = _nodes.Where(kv => kv.Key.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var (key, value) in moved)
            {
                _nodes.Remove(key);
                _nodes[destinationPrefix + key[sourcePrefix.Length..]] = value;
            }

            _nodes.Remove(source);
            _nodes[destination] = node;
        }
    }

    public void MoveToRecycleBin(string path)
    {
        var normalized = Norm(path);
        lock (_gate)
        {
            if (!_nodes.ContainsKey(normalized))
            {
                throw new FileSystemException(FileSystemErrorKind.NotFound, normalized);
            }

            var prefix = normalized.EndsWith('\\') ? normalized : normalized + "\\";
            foreach (var key in _nodes.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _nodes.Remove(key);
            }

            _nodes.Remove(normalized);
            RecycleBin.Add(normalized);
        }
    }

    public void SetAttributes(string path, FileAttributesFlags attributes)
    {
        lock (_gate)
        {
            _nodes[Norm(path)].Attributes = attributes;
        }
    }

    public void SetLastWriteTime(string path, DateTime lastWriteTime)
    {
        lock (_gate)
        {
            _nodes[Norm(path)].Modified = lastWriteTime;
        }
    }

    public bool IsSameVolume(string path1, string path2) =>
        string.Equals(RootOf(Norm(path1)), RootOf(Norm(path2)), StringComparison.OrdinalIgnoreCase);

    public string GetTempPath()
    {
        AddDirectory(@"C:\Temp");
        return @"C:\Temp";
    }

    private static string RootOf(string path)
    {
        if (path.Length >= 3 && path[1] == ':' && path[2] == '\\')
        {
            return path[..3];
        }

        var index = path.IndexOf('\\');
        return index < 0 ? path : path[..(index + 1)];
    }

    private static string? ParentOf(string path)
    {
        if (path.Length <= 3 && path.Length >= 2 && path[1] == ':')
        {
            return null;
        }

        var index = path.LastIndexOf('\\');
        if (index < 0)
        {
            return null;
        }

        var parent = path[..index];
        if (parent.Length == 2 && parent[1] == ':')
        {
            parent += "\\";
        }

        return parent.Length == 0 ? null : parent;
    }

    private void EnsureAncestors(string path)
    {
        var parent = ParentOf(path);
        while (parent != null)
        {
            if (!_nodes.ContainsKey(parent))
            {
                _nodes[parent] = new Node { IsDirectory = true, Attributes = FileAttributesFlags.Directory };
            }

            parent = ParentOf(parent);
        }
    }

    private sealed class CommitStream : MemoryStream
    {
        private readonly Action<byte[]> _onCommit;

        public CommitStream(Action<byte[]> onCommit)
        {
            _onCommit = onCommit;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _onCommit(ToArray());
            }

            base.Dispose(disposing);
        }
    }
}
