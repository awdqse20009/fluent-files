using System.Buffers;
using System.Threading.Channels;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Operations;

/// <summary>
/// Последовательная очередь файловых операций с прогрессом, паузой, отменой и разрешением конфликтов имён.
/// Копирование идёт через временный файл в папке назначения: целевой файл не повреждается, если операция
/// отменена или диск заполнен.
/// </summary>
public sealed class OperationQueue : IOperationQueue
{
    private const int CopyBufferSize = 256 * 1024;

    private readonly IFileSystem _fs;
    private readonly IConflictResolver _resolver;
    private readonly IAppLogger _logger;
    private readonly IDispatcher _dispatcher;
    private readonly Channel<FileOperation> _channel;
    private readonly List<FileOperation> _operations = new();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _workerTask;
    private int _unfinished;
    private TaskCompletionSource _idle = CreateCompletedTcs();
    private bool _disposed;

    public OperationQueue(
        IFileSystem fileSystem,
        IConflictResolver conflictResolver,
        IAppLogger? logger = null,
        IDispatcher? dispatcher = null)
    {
        _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _resolver = conflictResolver ?? throw new ArgumentNullException(nameof(conflictResolver));
        _logger = logger ?? NullLogger.Instance;
        _dispatcher = dispatcher ?? ImmediateDispatcher.Instance;
        _channel = Channel.CreateUnbounded<FileOperation>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _workerTask = Task.Run(WorkerLoopAsync);
    }

    public event EventHandler<FileOperation>? OperationAdded;

    public event EventHandler<FileOperation>? OperationChanged;

    public IReadOnlyList<FileOperation> Operations
    {
        get
        {
            lock (_gate)
            {
                return _operations.ToArray();
            }
        }
    }

    public FileOperation Enqueue(FileOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Sources.Count == 0)
        {
            throw new ArgumentException("Список источников пуст.", nameof(request));
        }

        FileOperation operation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            operation = new FileOperation(request, _dispatcher);
            _operations.Add(operation);
            if (_unfinished == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _unfinished++;
        }

        _channel.Writer.TryWrite(operation);
        Raise(OperationAdded, operation);
        Raise(OperationChanged, operation);
        return operation;
    }

    public void Pause(Guid id)
    {
        var operation = Find(id);
        if (operation is { State: FileOperationState.Running })
        {
            operation.RequestPause();
        }
    }

    public void Resume(Guid id)
    {
        var operation = Find(id);
        if (operation is { State: FileOperationState.Paused })
        {
            operation.RequestResume();
        }
    }

    public void Cancel(Guid id)
    {
        var operation = Find(id);
        if (operation == null || operation.IsFinished)
        {
            return;
        }

        operation.RequestCancel();
    }

    public void CancelAll()
    {
        foreach (var operation in Operations)
        {
            if (!operation.IsFinished)
            {
                operation.RequestCancel();
            }
        }
    }

    public void ClearFinished()
    {
        lock (_gate)
        {
            _operations.RemoveAll(o => o.IsFinished);
        }
    }

    public Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        Task task;
        lock (_gate)
        {
            task = _unfinished == 0 ? Task.CompletedTask : _idle.Task;
        }

        return task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        FileOperation[] snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            snapshot = _operations.ToArray();
        }

        foreach (var operation in snapshot)
        {
            if (!operation.IsFinished)
            {
                operation.RequestCancel();
            }
        }

        _channel.Writer.TryComplete();
        _shutdown.Cancel();
        try
        {
            _workerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Воркер уже остановлен.
        }

        _shutdown.Dispose();
    }

    private FileOperation? Find(Guid id)
    {
        lock (_gate)
        {
            return _operations.FirstOrDefault(o => o.Id == id);
        }
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_shutdown.Token).ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out var operation))
                {
                    try
                    {
                        if (!operation.CancelRequested)
                        {
                            await ProcessAsync(operation).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        operation.Finish(FileOperationState.Cancelled);
                    }
                    catch (Exception ex)
                    {
                        var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, operation.CurrentItem);
                        _logger.Error($"Операция «{operation.Title}» завершилась ошибкой.", ex);
                        operation.Fail(mapped.UserMessage);
                    }
                    finally
                    {
                        Raise(OperationChanged, operation);
                        CompleteOne();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Штатная остановка очереди.
        }
        catch (Exception ex)
        {
            _logger.Error("Цикл очереди операций аварийно остановлен.", ex);
        }
    }

    private void CompleteOne()
    {
        TaskCompletionSource? idle = null;
        lock (_gate)
        {
            _unfinished = Math.Max(0, _unfinished - 1);
            if (_unfinished == 0)
            {
                idle = _idle;
            }
        }

        idle?.TrySetResult();
    }

    private async Task ProcessAsync(FileOperation operation)
    {
        operation.SetState(FileOperationState.Running);
        Raise(OperationChanged, operation);

        switch (operation.Request.Kind)
        {
            case FileOperationKind.Copy:
                await ProcessTransferAsync(operation, move: false).ConfigureAwait(false);
                break;
            case FileOperationKind.Move:
                await ProcessTransferAsync(operation, move: true).ConfigureAwait(false);
                break;
            case FileOperationKind.Delete:
                await ProcessDeleteAsync(operation).ConfigureAwait(false);
                break;
            case FileOperationKind.Rename:
                await ProcessRenameAsync(operation).ConfigureAwait(false);
                break;
            default:
                throw new FileSystemException(FileSystemErrorKind.NotSupported, null, "Неизвестный тип операции.");
        }

        if (operation.CancelRequested)
        {
            operation.Finish(FileOperationState.Cancelled);
        }
        else if (operation.ItemsFailed > 0)
        {
            operation.Finish(FileOperationState.CompletedWithErrors);
        }
        else
        {
            operation.Finish(FileOperationState.Completed);
        }
    }

    // ---------------------------------------------------------------------
    // Копирование и перемещение
    // ---------------------------------------------------------------------

    private sealed class TransferContext
    {
        public TransferContext(FileOperation operation, bool move, string destinationDirectory)
        {
            Operation = operation;
            Move = move;
            DestinationDirectory = destinationDirectory;
        }

        public FileOperation Operation { get; }

        public bool Move { get; }

        public string DestinationDirectory { get; }

        public ConflictDecision? StickyDecision { get; set; }
    }

    private async Task ProcessTransferAsync(FileOperation operation, bool move)
    {
        var request = operation.Request;
        if (string.IsNullOrWhiteSpace(request.DestinationDirectory))
        {
            throw new FileSystemException(FileSystemErrorKind.InvalidName, null, "Не указана папка назначения.");
        }

        var destination = PathUtil.Normalize(request.DestinationDirectory);
        if (!_fs.DirectoryExists(destination))
        {
            throw new FileSystemException(FileSystemErrorKind.NotFound, destination);
        }

        var context = new TransferContext(operation, move, destination);

        operation.SetPhase("Подготовка…");
        long totalBytes = 0;
        var totalItems = 0;
        var sources = new List<FileEntry>();

        foreach (var raw in request.Sources)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            var source = PathUtil.Normalize(raw);
            var entry = _fs.GetEntry(source) ?? throw new FileSystemException(FileSystemErrorKind.NotFound, source);

            if (move && entry.IsDirectory && PathUtil.IsSameOrSubPathOf(destination, source))
            {
                throw new FileSystemException(
                    FileSystemErrorKind.InvalidName,
                    source,
                    "Нельзя переместить папку в саму себя или в её вложенную папку.");
            }

            sources.Add(entry);

            var target = PathUtil.Combine(destination, entry.Name);
            var canFastMoveDirectory = move
                && entry.IsDirectory
                && _fs.IsSameVolume(entry.FullPath, destination)
                && !_fs.DirectoryExists(target)
                && !_fs.FileExists(target);

            if (canFastMoveDirectory)
            {
                totalItems += 1;
            }
            else
            {
                var (bytes, items) = await ScanAsync(operation, entry).ConfigureAwait(false);
                totalBytes += bytes;
                totalItems += items;
            }
        }

        operation.SetTotals(totalBytes, totalItems);
        operation.SetPhase(move ? "Перемещение…" : "Копирование…");

        foreach (var entry in sources)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (operation.CancelRequested)
            {
                throw new OperationCanceledException(operation.Cts.Token);
            }

            try
            {
                await TransferEntryAsync(operation, context, entry, destination).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var mapped = FileErrorMapper.Map(ex, entry.FullPath);
                _logger.Warn($"Не удалось обработать «{entry.FullPath}».", ex);
                operation.AddError(entry.FullPath, mapped.UserMessage);
            }
        }
    }

    private async Task<(long Bytes, int Items)> ScanAsync(FileOperation operation, FileEntry entry)
    {
        await CheckpointAsync(operation).ConfigureAwait(false);

        if (!entry.IsDirectory)
        {
            return (entry.Size, 1);
        }

        long bytes = 0;
        var items = 1;

        IReadOnlyList<FileEntry> children;
        try
        {
            children = await _fs.ListAsync(entry.FullPath, operation.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Ошибку доступа к подпапке покажем на этапе переноса, чтобы не дублировать сообщения.
            _logger.Warn($"Не удалось прочитать папку «{entry.FullPath}» при подготовке операции.", ex);
            return (0, 1);
        }

        foreach (var child in children)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            var (childBytes, childItems) = await ScanAsync(operation, child).ConfigureAwait(false);
            bytes += childBytes;
            items += childItems;
        }

        return (bytes, items);
    }

    private async Task TransferEntryAsync(FileOperation operation, TransferContext context, FileEntry entry, string targetDirectory)
    {
        await CheckpointAsync(operation).ConfigureAwait(false);

        var targetPath = PathUtil.Combine(targetDirectory, entry.Name);

        if (context.Move && PathUtil.PathEquals(PathUtil.GetParent(entry.FullPath) ?? string.Empty, targetDirectory))
        {
            // Перемещение в ту же самую папку ничего не меняет.
            operation.IncrementSkipped();
            return;
        }

        var replace = false;
        if (_fs.FileExists(targetPath) || _fs.DirectoryExists(targetPath))
        {
            var targetIsDirectory = _fs.DirectoryExists(targetPath);

            if (entry.IsDirectory && targetIsDirectory)
            {
                // Папка копируется/перемещается поверх одноимённой папки: содержимое объединяется,
                // а конфликты решаются для каждого вложенного элемента (как в Проводнике).
                replace = true;
            }
            else
            {
                var resolution = await ResolveConflictAsync(operation, context, entry, targetPath).ConfigureAwait(false);
                switch (resolution.Decision)
                {
                    case ConflictDecision.Cancel:
                        operation.RequestCancel();
                        throw new OperationCanceledException(operation.Cts.Token);

                    case ConflictDecision.Skip:
                        operation.IncrementSkipped();
                        return;

                    case ConflictDecision.Rename:
                    {
                        var uniqueName = PathUtil.MakeUniqueName(
                            targetDirectory,
                            entry.Name,
                            path => _fs.FileExists(path) || _fs.DirectoryExists(path),
                            entry.IsDirectory);
                        targetPath = PathUtil.Combine(targetDirectory, uniqueName);
                        break;
                    }

                    case ConflictDecision.Replace:
                        replace = true;
                        break;
                }
            }
        }

        if (entry.IsDirectory)
        {
            await TransferDirectoryAsync(operation, context, entry, targetPath, replace).ConfigureAwait(false);
        }
        else
        {
            await TransferFileAsync(operation, context, entry, targetPath, replace).ConfigureAwait(false);
        }
    }

    private async Task<ConflictResolution> ResolveConflictAsync(
        FileOperation operation,
        TransferContext context,
        FileEntry source,
        string targetPath)
    {
        if (context.StickyDecision is { } sticky)
        {
            return new ConflictResolution(sticky, ApplyToAll: true);
        }

        var target = _fs.GetEntry(targetPath);
        var conflict = new ConflictInfo(
            source.FullPath,
            targetPath,
            source.IsDirectory,
            target?.IsDirectory ?? _fs.DirectoryExists(targetPath),
            source.Size,
            target?.Size ?? 0,
            source.Modified,
            target?.Modified ?? DateTime.MinValue);

        var resolution = await _resolver.ResolveAsync(conflict, operation.Cts.Token).ConfigureAwait(false);
        if (resolution.ApplyToAll && resolution.Decision != ConflictDecision.Cancel)
        {
            context.StickyDecision = resolution.Decision;
        }

        return resolution;
    }

    private async Task TransferDirectoryAsync(
        FileOperation operation,
        TransferContext context,
        FileEntry entry,
        string targetPath,
        bool replace)
    {
        if (!_fs.DirectoryExists(entry.FullPath))
        {
            throw new FileSystemException(FileSystemErrorKind.NotFound, entry.FullPath);
        }

        // На месте папки-назначения лежит файл.
        if (_fs.FileExists(targetPath) && !_fs.DirectoryExists(targetPath))
        {
            if (!replace)
            {
                throw new FileSystemException(FileSystemErrorKind.AlreadyExists, targetPath);
            }

            _fs.DeleteFile(targetPath);
        }

        var targetExists = _fs.DirectoryExists(targetPath);

        if (!targetExists && context.Move && _fs.IsSameVolume(entry.FullPath, targetPath))
        {
            // Быстрый перенос в пределах тома — одно переименование.
            await CheckpointAsync(operation).ConfigureAwait(false);
            _fs.MoveDirectory(entry.FullPath, targetPath);
            operation.CompleteItem(0, targetPath);
            return;
        }

        if (!targetExists)
        {
            _fs.CreateDirectory(targetPath);
        }

        IReadOnlyList<FileEntry> children;
        try
        {
            children = await _fs.ListAsync(entry.FullPath, operation.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var mapped = FileErrorMapper.Map(ex, entry.FullPath);
            _logger.Warn($"Не удалось прочитать папку «{entry.FullPath}».", ex);
            operation.AddError(entry.FullPath, mapped.UserMessage);
            return;
        }

        foreach (var child in children)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (operation.CancelRequested)
            {
                throw new OperationCanceledException(operation.Cts.Token);
            }

            try
            {
                await TransferEntryAsync(operation, context, child, targetPath).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var mapped = FileErrorMapper.Map(ex, child.FullPath);
                _logger.Warn($"Не удалось скопировать «{child.FullPath}».", ex);
                operation.AddError(child.FullPath, mapped.UserMessage);
            }
        }

        operation.CompleteItem(0, targetPath);

        if (context.Move)
        {
            try
            {
                _fs.DeleteDirectory(entry.FullPath, recursive: false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var mapped = FileErrorMapper.Map(ex, entry.FullPath);
                _logger.Warn($"Не удалось удалить исходную папку «{entry.FullPath}» после переноса.", ex);
                operation.AddError(entry.FullPath, mapped.UserMessage);
            }
        }
    }

    private async Task TransferFileAsync(
        FileOperation operation,
        TransferContext context,
        FileEntry entry,
        string targetPath,
        bool replace)
    {
        if (context.Move && _fs.IsSameVolume(entry.FullPath, targetPath))
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (replace && _fs.DirectoryExists(targetPath))
            {
                _fs.DeleteDirectory(targetPath, recursive: true);
            }

            _fs.MoveFile(entry.FullPath, targetPath, overwrite: replace);
            operation.CompleteItem(entry.Size, targetPath);
            return;
        }

        if (replace && _fs.DirectoryExists(targetPath))
        {
            _fs.DeleteDirectory(targetPath, recursive: true);
        }

        var targetDirectory = PathUtil.GetParent(targetPath) ?? context.DestinationDirectory;
        var tempPath = PathUtil.Combine(targetDirectory, "~ff-" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var source = _fs.OpenRead(entry.FullPath))
            using (var destination = _fs.CreateFile(tempPath))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                try
                {
                    int read;
                    while ((read = await source.ReadAsync(buffer.AsMemory(0, CopyBufferSize), operation.Cts.Token).ConfigureAwait(false)) > 0)
                    {
                        await CheckpointAsync(operation).ConfigureAwait(false);
                        await destination.WriteAsync(buffer.AsMemory(0, read), operation.Cts.Token).ConfigureAwait(false);
                        operation.AddBytes(read, targetPath);
                    }

                    await destination.FlushAsync(operation.Cts.Token).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            _fs.MoveFile(tempPath, targetPath, overwrite: true);
            TrySetLastWriteTime(targetPath, entry.Modified);
            operation.CompleteItem(0, targetPath);

            if (context.Move)
            {
                try
                {
                    _fs.DeleteFile(entry.FullPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var mapped = FileErrorMapper.Map(ex, entry.FullPath);
                    _logger.Warn($"Не удалось удалить исходный файл «{entry.FullPath}» после копирования.", ex);
                    operation.AddError(entry.FullPath, mapped.UserMessage);
                }
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (IOException ex) when (operation.CancelRequested)
        {
            TryDeleteFile(tempPath);
            throw new OperationCanceledException("Операция отменена.", ex, operation.Cts.Token);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            var mapped = FileErrorMapper.Map(ex, entry.FullPath);
            _logger.Warn($"Не удалось скопировать «{entry.FullPath}».", ex);
            operation.AddError(entry.FullPath, mapped.UserMessage);
        }
    }

    private void TrySetLastWriteTime(string path, DateTime modified)
    {
        try
        {
            _fs.SetLastWriteTime(path, modified);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось сохранить время изменения «{path}».", ex);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (_fs.FileExists(path))
            {
                _fs.DeleteFile(path);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось удалить временный файл «{path}».", ex);
        }
    }

    // ---------------------------------------------------------------------
    // Удаление
    // ---------------------------------------------------------------------

    private async Task ProcessDeleteAsync(FileOperation operation)
    {
        var request = operation.Request;
        var sources = new List<FileEntry>();

        foreach (var raw in request.Sources)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            var source = PathUtil.Normalize(raw);
            var entry = _fs.GetEntry(source);
            if (entry == null)
            {
                operation.AddError(source, FileErrorMapper.GetUserMessage(FileSystemErrorKind.NotFound, source));
                continue;
            }

            sources.Add(entry);
        }

        if (request.ToRecycleBin)
        {
            operation.SetPhase("Удаление в корзину…");
            operation.SetTotals(0, sources.Count);
            foreach (var entry in sources)
            {
                await CheckpointAsync(operation).ConfigureAwait(false);
                if (operation.CancelRequested)
                {
                    throw new OperationCanceledException(operation.Cts.Token);
                }

                try
                {
                    _fs.MoveToRecycleBin(entry.FullPath);
                    operation.CompleteItem(0, entry.FullPath);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var mapped = FileErrorMapper.Map(ex, entry.FullPath);
                    _logger.Error($"Не удалось отправить в корзину «{entry.FullPath}».", ex);
                    operation.AddError(entry.FullPath, mapped.UserMessage);
                }
            }

            return;
        }

        operation.SetPhase("Подготовка…");
        long totalBytes = 0;
        var totalItems = 0;
        foreach (var entry in sources)
        {
            var (bytes, items) = await ScanAsync(operation, entry).ConfigureAwait(false);
            totalBytes += bytes;
            totalItems += items;
        }

        operation.SetTotals(totalBytes, totalItems);
        operation.SetPhase("Удаление…");

        foreach (var entry in sources)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (operation.CancelRequested)
            {
                throw new OperationCanceledException(operation.Cts.Token);
            }

            await DeleteEntryAsync(operation, entry).ConfigureAwait(false);
        }
    }

    private async Task DeleteEntryAsync(FileOperation operation, FileEntry entry)
    {
        await CheckpointAsync(operation).ConfigureAwait(false);
        if (operation.CancelRequested)
        {
            throw new OperationCanceledException(operation.Cts.Token);
        }

        if (!entry.IsDirectory)
        {
            try
            {
                _fs.DeleteFile(entry.FullPath);
                operation.CompleteItem(entry.Size, entry.FullPath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var mapped = FileErrorMapper.Map(ex, entry.FullPath);
                _logger.Warn($"Не удалось удалить файл «{entry.FullPath}».", ex);
                operation.AddError(entry.FullPath, mapped.UserMessage);
            }

            return;
        }

        IReadOnlyList<FileEntry> children;
        try
        {
            children = await _fs.ListAsync(entry.FullPath, operation.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var mapped = FileErrorMapper.Map(ex, entry.FullPath);
            _logger.Warn($"Не удалось прочитать папку «{entry.FullPath}» перед удалением.", ex);
            operation.AddError(entry.FullPath, mapped.UserMessage);
            return;
        }

        foreach (var child in children)
        {
            await DeleteEntryAsync(operation, child).ConfigureAwait(false);
        }

        try
        {
            _fs.DeleteDirectory(entry.FullPath, recursive: false);
            operation.CompleteItem(0, entry.FullPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var mapped = FileErrorMapper.Map(ex, entry.FullPath);
            _logger.Warn($"Не удалось удалить папку «{entry.FullPath}».", ex);
            operation.AddError(entry.FullPath, mapped.UserMessage);
        }
    }

    // ---------------------------------------------------------------------
    // Переименование (одиночное и пакетное)
    // ---------------------------------------------------------------------

    private sealed record RenameMove(string Source, string Target, bool IsDirectory, bool AllowOverwrite);

    private async Task ProcessRenameAsync(FileOperation operation)
    {
        var request = operation.Request;
        var names = request.NewNames ?? Array.Empty<string>();
        if (names.Count != request.Sources.Count)
        {
            throw new FileSystemException(
                FileSystemErrorKind.InvalidName,
                null,
                "Количество новых имён не совпадает с количеством переименовываемых элементов.");
        }

        operation.SetPhase("Переименование…");
        operation.SetTotals(0, request.Sources.Count);

        var sourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in request.Sources)
        {
            sourceSet.Add(PathUtil.TryNormalize(raw, out var normalized) ? normalized : raw);
        }

        var moves = new List<RenameMove>();

        for (var i = 0; i < request.Sources.Count; i++)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (operation.CancelRequested)
            {
                throw new OperationCanceledException(operation.Cts.Token);
            }

            var source = PathUtil.Normalize(request.Sources[i]);
            var newName = (names[i] ?? string.Empty).Trim();

            if (!PathUtil.IsValidFileName(newName, out var validationError))
            {
                operation.AddError(source, validationError ?? "Недопустимое имя.");
                continue;
            }

            var entry = _fs.GetEntry(source);
            if (entry == null)
            {
                operation.AddError(source, FileErrorMapper.GetUserMessage(FileSystemErrorKind.NotFound, source));
                continue;
            }

            var parent = PathUtil.GetParent(source) ?? PathUtil.GetRoot(source);
            var target = PathUtil.Combine(parent, newName);

            if (string.Equals(source, target, StringComparison.Ordinal))
            {
                operation.CompleteItem(0, target);
                continue;
            }

            var caseOnly = PathUtil.PathEquals(source, target);
            var targetIsOtherSource = sourceSet.Contains(target) && !caseOnly;
            var allowOverwrite = false;

            if (!caseOnly && !targetIsOtherSource && (_fs.FileExists(target) || _fs.DirectoryExists(target)))
            {
                var existing = _fs.GetEntry(target);
                var conflict = new ConflictInfo(
                    source,
                    target,
                    entry.IsDirectory,
                    existing?.IsDirectory ?? _fs.DirectoryExists(target),
                    entry.Size,
                    existing?.Size ?? 0,
                    entry.Modified,
                    existing?.Modified ?? DateTime.MinValue);

                var resolution = await _resolver.ResolveAsync(conflict, operation.Cts.Token).ConfigureAwait(false);
                switch (resolution.Decision)
                {
                    case ConflictDecision.Cancel:
                        operation.RequestCancel();
                        throw new OperationCanceledException(operation.Cts.Token);

                    case ConflictDecision.Skip:
                        operation.IncrementSkipped();
                        continue;

                    case ConflictDecision.Rename:
                        newName = PathUtil.MakeUniqueName(
                            parent,
                            newName,
                            path => _fs.FileExists(path) || _fs.DirectoryExists(path),
                            entry.IsDirectory);
                        target = PathUtil.Combine(parent, newName);
                        break;

                    case ConflictDecision.Replace:
                        if (entry.IsDirectory || _fs.DirectoryExists(target))
                        {
                            operation.AddError(target, "Нельзя заменить папку с таким именем. Выберите другое имя или пропустите элемент.");
                            continue;
                        }

                        allowOverwrite = true;
                        break;
                }
            }

            moves.Add(new RenameMove(source, target, entry.IsDirectory, allowOverwrite));
        }

        if (moves.Count == 0)
        {
            return;
        }

        var moveSources = new HashSet<string>(moves.Select(m => m.Source), StringComparer.OrdinalIgnoreCase);
        var needsTwoPhase = moves.Any(m =>
            PathUtil.PathEquals(m.Source, m.Target)
            || (!PathUtil.PathEquals(m.Source, m.Target) && moveSources.Contains(m.Target)));

        if (!needsTwoPhase)
        {
            foreach (var move in moves)
            {
                await CheckpointAsync(operation).ConfigureAwait(false);
                if (operation.CancelRequested)
                {
                    throw new OperationCanceledException(operation.Cts.Token);
                }

                try
                {
                    if (move.IsDirectory)
                    {
                        _fs.MoveDirectory(move.Source, move.Target);
                    }
                    else
                    {
                        _fs.MoveFile(move.Source, move.Target, move.AllowOverwrite);
                    }

                    operation.CompleteItem(0, move.Target);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var mapped = FileErrorMapper.Map(ex, move.Source);
                    _logger.Warn($"Не удалось переименовать «{move.Source}».", ex);
                    operation.AddError(move.Source, mapped.UserMessage);
                }
            }

            return;
        }

        // Двухфазное переименование: сначала все элементы получают временные имена,
        // затем — итоговые. Это позволяет менять только регистр и делать обмен именами.
        var staged = new List<(string Temp, RenameMove Move)>();
        try
        {
            foreach (var move in moves)
            {
                await CheckpointAsync(operation).ConfigureAwait(false);
                if (operation.CancelRequested)
                {
                    throw new OperationCanceledException(operation.Cts.Token);
                }

                var parent = PathUtil.GetParent(move.Source) ?? PathUtil.GetRoot(move.Source);
                var temp = PathUtil.Combine(parent, "~ff-" + Guid.NewGuid().ToString("N") + ".tmp");
                if (move.IsDirectory)
                {
                    _fs.MoveDirectory(move.Source, temp);
                }
                else
                {
                    _fs.MoveFile(move.Source, temp, overwrite: false);
                }

                staged.Add((temp, move));
            }
        }
        catch (OperationCanceledException)
        {
            RollbackStaged(staged, 0, operation);
            throw;
        }
        catch (Exception ex)
        {
            var mapped = FileErrorMapper.Map(ex);
            _logger.Warn("Не удалось подготовить переименование, выполняется откат.", ex);
            RollbackStaged(staged, 0, operation);
            operation.AddError(mapped.Path ?? string.Empty, mapped.UserMessage);
            return;
        }

        for (var i = 0; i < staged.Count; i++)
        {
            await CheckpointAsync(operation).ConfigureAwait(false);
            if (operation.CancelRequested)
            {
                RollbackStaged(staged, i, operation);
                throw new OperationCanceledException(operation.Cts.Token);
            }

            var (temp, move) = staged[i];
            try
            {
                if (move.IsDirectory)
                {
                    _fs.MoveDirectory(temp, move.Target);
                }
                else
                {
                    _fs.MoveFile(temp, move.Target, move.AllowOverwrite);
                }

                operation.CompleteItem(0, move.Target);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var mapped = FileErrorMapper.Map(ex, move.Source);
                _logger.Warn($"Не удалось переименовать «{move.Source}» в «{move.Target}».", ex);
                operation.AddError(move.Source, mapped.UserMessage);
                try
                {
                    if (move.IsDirectory)
                    {
                        _fs.MoveDirectory(temp, move.Source);
                    }
                    else
                    {
                        _fs.MoveFile(temp, move.Source, overwrite: false);
                    }
                }
                catch (Exception rollbackEx)
                {
                    _logger.Error($"Не удалось вернуть исходное имя «{move.Source}».", rollbackEx);
                }
            }
        }
    }

    private void RollbackStaged(List<(string Temp, RenameMove Move)> staged, int fromIndex, FileOperation operation)
    {
        for (var i = staged.Count - 1; i >= fromIndex; i--)
        {
            var (temp, move) = staged[i];
            try
            {
                if (move.IsDirectory)
                {
                    _fs.MoveDirectory(temp, move.Source);
                }
                else
                {
                    _fs.MoveFile(temp, move.Source, overwrite: false);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Не удалось откатить временное имя «{temp}» → «{move.Source}».", ex);
                operation.AddError(temp, "Не удалось вернуть исходное имя после отмены. Проверьте папку вручную.");
            }
        }
    }

    // ---------------------------------------------------------------------
    // Вспомогательное
    // ---------------------------------------------------------------------

    private static Task CheckpointAsync(FileOperation operation)
    {
        operation.Gate.Wait(operation.Cts.Token);
        if (operation.CancelRequested)
        {
            throw new OperationCanceledException(operation.Cts.Token);
        }

        return Task.CompletedTask;
    }

    private void Raise(EventHandler<FileOperation>? handler, FileOperation operation)
    {
        if (handler == null)
        {
            return;
        }

        void Invoke() => handler(this, operation);

        if (_dispatcher.HasThreadAccess)
        {
            Invoke();
        }
        else
        {
            _dispatcher.Post(Invoke);
        }
    }

    private static TaskCompletionSource CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }
}
