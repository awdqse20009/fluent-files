using System.Runtime.InteropServices;
using System.Text;
using FluentFiles.App.Interop;
using FluentFiles.Core.FileSystem;

namespace FluentFiles.App.Services;

public sealed record ClipboardContent(IReadOnlyList<string> Paths, bool IsCut, string? Text)
{
    public bool HasFiles => Paths.Count > 0;
}

public interface IClipboardService
{
    /// <summary>Помещает список путей в системный буфер обмена (CF_HDROP + Preferred DropEffect).</summary>
    void SetFiles(IReadOnlyList<string> paths, bool cut);

    ClipboardContent? GetContent();

    void SetText(string text);

    string? GetText();

    void Clear();
}

/// <summary>Работа с системным буфером обмена через Win32: совместимо с Проводником в обе стороны.</summary>
public sealed class Win32ClipboardService : IClipboardService
{
    private static readonly uint DropEffectFormat = NativeMethods.RegisterClipboardFormatW("Preferred DropEffect");

    public void SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var dropFiles = BuildDropFiles(paths);
        var effect = BitConverter.GetBytes(cut ? NativeMethods.DROPEFFECT_MOVE : NativeMethods.DROPEFFECT_COPY);

        if (!OpenWithRetry())
        {
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, "Не удалось открыть буфер обмена. Попробуйте ещё раз.");
        }

        try
        {
            NativeMethods.EmptyClipboard();
            SetMemory(NativeMethods.CF_HDROP, dropFiles);
            SetMemory(DropEffectFormat, effect);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public ClipboardContent? GetContent()
    {
        if (!OpenWithRetry())
        {
            return null;
        }

        try
        {
            if (NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP))
            {
                var hDrop = NativeMethods.GetClipboardData(NativeMethods.CF_HDROP);
                if (hDrop != IntPtr.Zero)
                {
                    var count = NativeMethods.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
                    var paths = new List<string>((int)Math.Min(count, 10_000));
                    for (uint i = 0; i < count; i++)
                    {
                        var length = NativeMethods.DragQueryFileW(hDrop, i, null, 0);
                        if (length == 0)
                        {
                            continue;
                        }

                        var builder = new StringBuilder((int)length + 1);
                        NativeMethods.DragQueryFileW(hDrop, i, builder, (uint)builder.Capacity);
                        var path = builder.ToString();
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            paths.Add(path);
                        }
                    }

                    var isCut = false;
                    if (NativeMethods.IsClipboardFormatAvailable(DropEffectFormat))
                    {
                        var hEffect = NativeMethods.GetClipboardData(DropEffectFormat);
                        if (hEffect != IntPtr.Zero)
                        {
                            var pointer = NativeMethods.GlobalLock(hEffect);
                            if (pointer != IntPtr.Zero)
                            {
                                try
                                {
                                    var effect = unchecked((uint)Marshal.ReadInt32(pointer));
                                    isCut = (effect & NativeMethods.DROPEFFECT_MOVE) != 0 && (effect & NativeMethods.DROPEFFECT_COPY) == 0;
                                }
                                finally
                                {
                                    NativeMethods.GlobalUnlock(hEffect);
                                }
                            }
                        }
                    }

                    return new ClipboardContent(paths, isCut, null);
                }
            }

            var text = ReadTextCore();
            if (text != null)
            {
                return new ClipboardContent(Array.Empty<string>(), false, text);
            }

            return null;
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public void SetText(string text)
    {
        if (!OpenWithRetry())
        {
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, "Не удалось открыть буфер обмена. Попробуйте ещё раз.");
        }

        try
        {
            NativeMethods.EmptyClipboard();
            var bytes = Encoding.Unicode.GetBytes((text ?? string.Empty) + "\0");
            SetMemory(NativeMethods.CF_UNICODETEXT, bytes);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public string? GetText()
    {
        if (!OpenWithRetry())
        {
            return null;
        }

        try
        {
            return ReadTextCore();
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public void Clear()
    {
        if (!OpenWithRetry())
        {
            return;
        }

        try
        {
            NativeMethods.EmptyClipboard();
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private static string? ReadTextCore()
    {
        if (!NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_UNICODETEXT))
        {
            return null;
        }

        var handle = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var pointer = NativeMethods.GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            NativeMethods.GlobalUnlock(handle);
        }
    }

    private static bool OpenWithRetry()
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return false;
    }

    private static void SetMemory(uint format, byte[] bytes)
    {
        var handle = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE | NativeMethods.GMEM_ZEROINIT, (UIntPtr)(uint)bytes.Length);
        if (handle == IntPtr.Zero)
        {
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, "Недостаточно памяти для буфера обмена.");
        }

        var pointer = NativeMethods.GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(handle);
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, "Не удалось заполнить буфер обмена.");
        }

        try
        {
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
        }
        finally
        {
            NativeMethods.GlobalUnlock(handle);
        }

        if (NativeMethods.SetClipboardData(format, handle) == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(handle);
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, "Не удалось записать данные в буфер обмена.");
        }
    }

    private static byte[] BuildDropFiles(IReadOnlyList<string> paths)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        // DROPFILES: pFiles=20, pt=(0,0), fNC=0, fWide=1
        writer.Write((uint)20);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(1);

        foreach (var path in paths)
        {
            writer.Write(Encoding.Unicode.GetBytes(path));
            writer.Write((ushort)0);
        }

        writer.Write((ushort)0);
        writer.Flush();
        return stream.ToArray();
    }
}
