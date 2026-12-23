using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FluentFiles.App.Interop;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.Models;

namespace FluentFiles.App.Services;

/// <summary>
/// Извлекает значки оболочки Windows через SHGetFileInfo и кэширует их как PNG.
/// Для обычных файлов ключ кэша — расширение (быстро для папок с 10 000+ файлов),
/// для папок — общий значок, для .exe/.lnk/.ico — конкретный файл.
/// </summary>
public sealed class ShellIconService
{
    private static readonly HashSet<string> PerFileIconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".ico", ".lnk", ".url", ".cur", ".ani", ".msi", ".cpl", ".scr"
    };

    private readonly ConcurrentDictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly IAppLogger _logger;

    public ShellIconService(IAppLogger logger)
    {
        _logger = logger;
    }

    public byte[]? GetIconPng(FileEntry entry, bool large)
    {
        var size = large ? "L" : "S";

        if (entry.IsDirectory)
        {
            return GetCached("dir|" + size, () =>
                ExtractIconBytes(entry.FullPath, 0, large, useFileAttributes: false)
                ?? ExtractIconBytes("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY, large, useFileAttributes: true));
        }

        var extension = entry.Extension;
        if (extension.Length > 0 && PerFileIconExtensions.Contains(extension))
        {
            return GetCached("file|" + entry.FullPath + "|" + size, () =>
                ExtractIconBytes(entry.FullPath, 0, large, useFileAttributes: false)
                ?? ExtractExtensionIcon(extension, large));
        }

        return GetCached("ext|" + extension.ToLowerInvariant() + "|" + size, () => ExtractExtensionIcon(extension, large));
    }

    public byte[]? GetDriveIconPng(string rootPath, bool large)
    {
        var size = large ? "L" : "S";
        return GetCached("drive|" + rootPath + "|" + size, () =>
            ExtractIconBytes(rootPath, 0, large, useFileAttributes: false)
            ?? ExtractIconBytes("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY, large, useFileAttributes: true));
    }

    private byte[]? ExtractExtensionIcon(string extension, bool large)
    {
        return ExtractIconBytes("file" + extension, NativeMethods.FILE_ATTRIBUTE_NORMAL, large, useFileAttributes: true)
               ?? ExtractIconBytes("file", NativeMethods.FILE_ATTRIBUTE_NORMAL, large, useFileAttributes: true);
    }

    private byte[]? GetCached(string key, Func<byte[]?> factory)
    {
        return _cache.GetOrAdd(key, _ =>
        {
            try
            {
                return factory();
            }
            catch (Exception ex)
            {
                _logger.Warn($"Ошибка извлечения значка оболочки: {key}.", ex);
                return null;
            }
        });
    }

    private byte[]? ExtractIconBytes(string path, uint attributes, bool large, bool useFileAttributes)
    {
        var flags = NativeMethods.SHGFI_ICON | (large ? NativeMethods.SHGFI_LARGEICON : NativeMethods.SHGFI_SMALLICON);
        if (useFileAttributes)
        {
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
        }

        // SHGetFileInfo иногда возвращает hIcon = 0 при первом обращении (например, к только что созданной папке),
        // поэтому делаем несколько попыток.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var info = new NativeMethods.SHFILEINFO();
            var result = NativeMethods.SHGetFileInfoW(
                path,
                attributes,
                ref info,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                flags);

            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                using var icon = (Icon)Icon.FromHandle(info.hIcon).Clone();
                using var bitmap = icon.ToBitmap();
                using var stream = new MemoryStream();
                bitmap.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
            finally
            {
                NativeMethods.DestroyIcon(info.hIcon);
            }
        }

        return null;
    }
}
