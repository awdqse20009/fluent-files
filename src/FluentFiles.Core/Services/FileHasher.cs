using System.Buffers;
using System.Security.Cryptography;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;

namespace FluentFiles.Core.Services;

public static class FileHasher
{
    private const int BufferSize = 256 * 1024;

    /// <summary>Считает SHA-256 файла через IFileSystem, сообщая о прочитанных байтах.</summary>
    public static async Task<string> ComputeSha256Async(
        IFileSystem fileSystem,
        string path,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        using var stream = fileSystem.OpenRead(path);
        using var sha = SHA256.Create();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                total += read;
                progress?.Report(total);
            }

            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
