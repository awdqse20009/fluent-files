using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FluentFiles.App.Interop;
using FluentFiles.Core.FileSystem;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT;

namespace FluentFiles.App.Services;

public interface IShellLauncher
{
    Task OpenAsync(string path);

    Task OpenWithAsync(string path);

    Task ShowPropertiesAsync(IntPtr hwnd, string path);

    Task ShowShareUIAsync(IntPtr hwnd, IReadOnlyList<string> paths);

    Task OpenTerminalAsync(string directory);

    void OpenNewWindow(string? path);

    bool RestartElevated(string? path);

    Task<IReadOnlyList<string>> GetNetworkComputersAsync(CancellationToken cancellationToken = default);

    bool IsElevated { get; }
}

/// <summary>Запуск файлов и системных диалогов через оболочку Windows.</summary>
public sealed class ShellLauncher : IShellLauncher
{
    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow([In] IntPtr appWindow, [In] ref Guid riid);

        void ShowShareUIForWindow(IntPtr appWindow);
    }

    private static readonly Guid DataTransferManagerIid = new(0xa5caee9b, 0x8708, 0x49d1, 0x8d, 0x36, 0x67, 0xd2, 0x5a, 0x8d, 0xa0, 0x0c);

    private DataTransferManager? _shareManager;

    public bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public Task OpenAsync(string path)
    {
        return Task.Run(() =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Win32Exception ex)
            {
                throw new FileSystemException(
                    FileSystemErrorKind.Unknown,
                    path,
                    $"Не удалось открыть «{PathUtil.GetName(path)}»: {ex.Message}",
                    ex);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                throw new FileSystemException(FileSystemErrorKind.Unknown, path, $"Не удалось открыть «{PathUtil.GetName(path)}»: {ex.Message}", ex);
            }
        });
    }

    public Task OpenWithAsync(string path)
    {
        return Task.Run(() =>
        {
            if (!ShellExecute(path, "openas", IntPtr.Zero, NativeMethods.SEE_MASK_INVOKEIDLIST))
            {
                var error = Marshal.GetLastWin32Error();
                throw new FileSystemException(
                    FileSystemErrorKind.Unknown,
                    path,
                    $"Не удалось открыть диалог «Открыть с помощью» (код {error}).");
            }
        });
    }

    public Task ShowPropertiesAsync(IntPtr hwnd, string path)
    {
        if (!ShellExecute(path, "properties", hwnd, NativeMethods.SEE_MASK_INVOKEIDLIST))
        {
            var error = Marshal.GetLastWin32Error();
            throw new FileSystemException(
                FileSystemErrorKind.Unknown,
                path,
                $"Не удалось открыть свойства элемента (код {error}).");
        }

        return Task.CompletedTask;
    }

    public Task ShowShareUIAsync(IntPtr hwnd, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return Task.CompletedTask;
        }

        try
        {
            IDataTransferManagerInterop interop = DataTransferManager.As<IDataTransferManagerInterop>();
            var iid = DataTransferManagerIid;
            var pointer = interop.GetForWindow(hwnd, ref iid);
            var manager = MarshalInterface<DataTransferManager>.FromAbi(pointer);
            _shareManager = manager;

            manager.DataRequested += async (_, args) =>
            {
                var deferral = args.Request.GetDeferral();
                try
                {
                    args.Request.Data.Properties.Title = paths.Count == 1
                        ? PathUtil.GetName(paths[0])
                        : $"Поделиться: {Formatting.FormatItems(paths.Count)}";
                    args.Request.Data.Properties.Description = "Fluent Files";

                    var items = new List<IStorageItem>();
                    foreach (var path in paths.Take(100))
                    {
                        try
                        {
                            if (Directory.Exists(path))
                            {
                                items.Add(await StorageFolder.GetFolderFromPathAsync(path));
                            }
                            else if (File.Exists(path))
                            {
                                items.Add(await StorageFile.GetFileFromPathAsync(path));
                            }
                        }
                        catch (Exception)
                        {
                            // Пропускаем элемент, который оболочка не смогла открыть.
                        }
                    }

                    if (items.Count > 0)
                    {
                        args.Request.Data.SetStorageItems(items);
                    }
                    else
                    {
                        args.Request.Data.SetText(string.Join(Environment.NewLine, paths));
                    }

                    args.Request.Data.RequestedOperation = DataPackageOperation.Copy;
                }
                finally
                {
                    deferral.Complete();
                }
            };

            interop.ShowShareUIForWindow(hwnd);
        }
        catch (Exception ex) when (ex is not FileSystemException)
        {
            throw new FileSystemException(FileSystemErrorKind.Unknown, null, $"Не удалось открыть окно «Поделиться»: {ex.Message}", ex);
        }

        return Task.CompletedTask;
    }

    public Task OpenTerminalAsync(string directory)
    {
        return Task.Run(() =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{directory}\"") { UseShellExecute = true });
            }
            catch (Win32Exception)
            {
                var escaped = directory.Replace("'", "''");
                Process.Start(new ProcessStartInfo(
                    "powershell.exe",
                    $"-NoExit -Command \"Set-Location -LiteralPath '{escaped}'\"")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Directory.Exists(directory) ? directory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                });
            }
        });
    }

    public void OpenNewWindow(string? path)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return;
        }

        var arguments = string.IsNullOrWhiteSpace(path) ? string.Empty : $"\"{path}\"";
        Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true });
    }

    public bool RestartElevated(string? path)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        try
        {
            var arguments = string.IsNullOrWhiteSpace(path) ? string.Empty : $"\"{path}\"";
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception)
        {
            // Пользователь отклонил запрос UAC.
            return false;
        }
    }

    public Task<IReadOnlyList<string>> GetNetworkComputersAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => EnumerateNetwork(cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<string> EnumerateNetwork(CancellationToken cancellationToken)
    {
        var names = new List<string>();
        var result = NativeMethods.WNetOpenEnumW(NativeMethods.RESOURCE_CONTEXT, NativeMethods.RESOURCETYPE_DISK, 0, IntPtr.Zero, out var handle);
        if (result != NativeMethods.NO_ERROR || handle == IntPtr.Zero)
        {
            throw new FileSystemException(FileSystemErrorKind.NetworkUnavailable, null, "Сеть недоступна или отключена.");
        }

        try
        {
            var bufferSize = 32u * 1024u;
            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                var structSize = Marshal.SizeOf<NativeMethods.NETRESOURCE>();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    uint count = 0xFFFFFFFF;
                    var size = bufferSize;
                    var rc = NativeMethods.WNetEnumResourceW(handle, ref count, buffer, ref size);
                    if (rc == NativeMethods.ERROR_MORE_DATA)
                    {
                        bufferSize = Math.Max(size, bufferSize * 2);
                        Marshal.FreeHGlobal(buffer);
                        buffer = Marshal.AllocHGlobal((int)bufferSize);
                        continue;
                    }

                    if (rc != NativeMethods.NO_ERROR)
                    {
                        break;
                    }

                    if (count == 0 || count == 0xFFFFFFFF)
                    {
                        break;
                    }

                    for (var i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<NativeMethods.NETRESOURCE>(IntPtr.Add(buffer, i * structSize));
                        var remote = item.lpRemoteName;
                        if (!string.IsNullOrWhiteSpace(remote) && !names.Contains(remote, StringComparer.OrdinalIgnoreCase))
                        {
                            names.Add(remote);
                        }
                    }

                    break;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeMethods.WNetCloseEnum(handle);
        }

        if (names.Count == 0)
        {
            throw new FileSystemException(FileSystemErrorKind.NetworkUnavailable, null, "В сети не найдено доступных компьютеров или общих ресурсов.");
        }

        return names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool ShellExecute(string path, string verb, IntPtr hwnd, uint mask)
    {
        var info = new NativeMethods.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.SHELLEXECUTEINFO>(),
            fMask = mask,
            hwnd = hwnd,
            lpVerb = verb,
            lpFile = path,
            nShow = NativeMethods.SW_SHOW
        };

        return NativeMethods.ShellExecuteExW(ref info);
    }
}
