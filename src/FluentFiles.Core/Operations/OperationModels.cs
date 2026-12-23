using System.ComponentModel;
using System.Runtime.CompilerServices;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;

namespace FluentFiles.Core.Operations;

public enum FileOperationKind
{
    Copy,
    Move,
    Delete,
    Rename
}

public enum FileOperationState
{
    Pending,
    Running,
    Paused,
    Completed,
    CompletedWithErrors,
    Cancelled,
    Failed
}

public enum ConflictDecision
{
    Replace,
    Skip,
    Rename,
    Cancel
}

/// <summary>Запрос на операцию. Очередь выполняет запросы строго последовательно.</summary>
public sealed record FileOperationRequest
{
    public required FileOperationKind Kind { get; init; }

    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();

    public string? DestinationDirectory { get; init; }

    /// <summary>Новые имена для Kind = Rename (по одному на каждый источник).</summary>
    public IReadOnlyList<string>? NewNames { get; init; }

    public bool ToRecycleBin { get; init; }

    public string? Title { get; init; }

    public static FileOperationRequest Copy(IEnumerable<string> sources, string destinationDirectory) => new()
    {
        Kind = FileOperationKind.Copy,
        Sources = sources.ToArray(),
        DestinationDirectory = destinationDirectory
    };

    public static FileOperationRequest Move(IEnumerable<string> sources, string destinationDirectory) => new()
    {
        Kind = FileOperationKind.Move,
        Sources = sources.ToArray(),
        DestinationDirectory = destinationDirectory
    };

    public static FileOperationRequest Delete(IEnumerable<string> sources, bool toRecycleBin) => new()
    {
        Kind = FileOperationKind.Delete,
        Sources = sources.ToArray(),
        ToRecycleBin = toRecycleBin
    };

    public static FileOperationRequest Rename(string source, string newName) => new()
    {
        Kind = FileOperationKind.Rename,
        Sources = new[] { source },
        NewNames = new[] { newName }
    };

    public static FileOperationRequest RenameMany(IReadOnlyList<string> sources, IReadOnlyList<string> newNames) => new()
    {
        Kind = FileOperationKind.Rename,
        Sources = sources,
        NewNames = newNames
    };
}

public sealed record ConflictInfo(
    string SourcePath,
    string TargetPath,
    bool SourceIsDirectory,
    bool TargetIsDirectory,
    long SourceSize,
    long TargetSize,
    DateTime SourceModified,
    DateTime TargetModified);

public sealed record ConflictResolution(ConflictDecision Decision, bool ApplyToAll = false);

public interface IConflictResolver
{
    Task<ConflictResolution> ResolveAsync(ConflictInfo conflict, CancellationToken cancellationToken);
}

/// <summary>Автоматическое разрешение конфликтов — используется в тестах и как запасной вариант.</summary>
public sealed class AutoConflictResolver : IConflictResolver
{
    private readonly ConflictDecision _decision;
    private readonly bool _applyToAll;

    public AutoConflictResolver(ConflictDecision decision = ConflictDecision.Replace, bool applyToAll = false)
    {
        _decision = decision;
        _applyToAll = applyToAll;
    }

    public Task<ConflictResolution> ResolveAsync(ConflictInfo conflict, CancellationToken cancellationToken) =>
        Task.FromResult(new ConflictResolution(_decision, _applyToAll));
}

public sealed record OperationError(string Path, string Message);

/// <summary>
/// Состояние операции в очереди. Свойства меняются из рабочего потока, уведомления
/// отправляются через IDispatcher, поэтому объект можно биндить в UI.
/// </summary>
public sealed class FileOperation : INotifyPropertyChanged
{
    private const int ProgressNotifyIntervalMs = 60;

    private readonly IDispatcher _dispatcher;
    private readonly List<OperationError> _errors = new();
    private readonly object _errorsGate = new();
    private FileOperationState _state = FileOperationState.Pending;
    private string? _currentItem;
    private string? _phase;
    private string? _errorMessage;
    private long _bytesTotal;
    private long _bytesDone;
    private int _itemsTotal;
    private int _itemsDone;
    private int _itemsSkipped;
    private int _itemsFailed;
    private long _lastNotifyTick;

    internal FileOperation(FileOperationRequest request, IDispatcher dispatcher)
    {
        Request = request;
        _dispatcher = dispatcher;
        Title = request.Title ?? BuildTitle(request);
    }

    public Guid Id { get; } = Guid.NewGuid();

    public FileOperationRequest Request { get; }

    public string Title { get; }

    public FileOperationState State => _state;

    public string? CurrentItem => _currentItem;

    public string? Phase => _phase;

    public string? ErrorMessage => _errorMessage;

    public long BytesTotal => _bytesTotal;

    public long BytesDone => _bytesDone;

    public int ItemsTotal => _itemsTotal;

    public int ItemsDone => _itemsDone;

    public int ItemsSkipped => _itemsSkipped;

    public int ItemsFailed => _itemsFailed;

    public IReadOnlyList<OperationError> Errors
    {
        get
        {
            lock (_errorsGate)
            {
                return _errors.ToArray();
            }
        }
    }

    /// <summary>Прогресс от 0 до 1. У завершённой операции всегда равен 1.</summary>
    public double Progress
    {
        get
        {
            if (IsFinished)
            {
                return 1.0;
            }

            if (_bytesTotal > 0)
            {
                return Math.Clamp((double)_bytesDone / _bytesTotal, 0, 1);
            }

            if (_itemsTotal > 0)
            {
                return Math.Clamp((double)_itemsDone / _itemsTotal, 0, 1);
            }

            return 0;
        }
    }

    public bool IsFinished => _state is FileOperationState.Completed or FileOperationState.CompletedWithErrors
        or FileOperationState.Cancelled or FileOperationState.Failed;

    public bool IsPaused => _state == FileOperationState.Paused;

    public bool CanPause => _state is FileOperationState.Running or FileOperationState.Paused;

    public bool CanCancel => _state is FileOperationState.Pending or FileOperationState.Running or FileOperationState.Paused;

    public string StatusText => _state switch
    {
        FileOperationState.Pending => "В очереди",
        FileOperationState.Running => "Выполняется",
        FileOperationState.Paused => "Приостановлено",
        FileOperationState.Completed => "Завершено",
        FileOperationState.CompletedWithErrors => $"Завершено с ошибками: {_itemsFailed}",
        FileOperationState.Cancelled => "Отменено",
        FileOperationState.Failed => "Ошибка",
        _ => string.Empty
    };

    public string ProgressText
    {
        get
        {
            if (_itemsTotal > 0)
            {
                return $"{_itemsDone} из {_itemsTotal}";
            }

            if (_bytesTotal > 0)
            {
                return $"{Formatting.FormatSize(_bytesDone)} из {Formatting.FormatSize(_bytesTotal)}";
            }

            return string.Empty;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal CancellationTokenSource Cts { get; } = new();

    internal PauseGate Gate { get; } = new();

    internal volatile bool CancelRequested;

    internal void RequestPause()
    {
        if (_state != FileOperationState.Running)
        {
            return;
        }

        Gate.Pause();
        _state = FileOperationState.Paused;
        RaiseStateProperties();
    }

    internal void RequestResume()
    {
        if (_state != FileOperationState.Paused)
        {
            return;
        }

        Gate.Resume();
        _state = FileOperationState.Running;
        RaiseStateProperties();
    }

    internal void RequestCancel()
    {
        CancelRequested = true;
        try
        {
            Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Операция уже завершена.
        }

        Gate.Resume();
        if (_state == FileOperationState.Pending)
        {
            Finish(FileOperationState.Cancelled);
        }
    }

    internal void SetState(FileOperationState state)
    {
        if (IsFinished)
        {
            return;
        }

        _state = state;
        RaiseStateProperties();
    }

    internal void SetPhase(string phase)
    {
        _phase = phase;
        Raise(nameof(Phase));
    }

    internal void SetTotals(long bytesTotal, int itemsTotal)
    {
        _bytesTotal = bytesTotal;
        _itemsTotal = itemsTotal;
        _lastNotifyTick = 0;
        Raise(nameof(BytesTotal), nameof(ItemsTotal), nameof(Progress), nameof(ProgressText));
    }

    internal void AddBytes(long delta, string currentItem)
    {
        _bytesDone += delta;
        _currentItem = currentItem;
        ThrottledRaise(nameof(BytesDone), nameof(CurrentItem), nameof(Progress));
    }

    internal void CompleteItem(long additionalBytes, string? currentItem = null)
    {
        _itemsDone++;
        _bytesDone += additionalBytes;
        if (currentItem != null)
        {
            _currentItem = currentItem;
        }

        ThrottledRaise(nameof(ItemsDone), nameof(BytesDone), nameof(CurrentItem), nameof(Progress), nameof(ProgressText));
    }

    internal void IncrementSkipped(int count = 1)
    {
        _itemsSkipped += count;
        Raise(nameof(ItemsSkipped));
    }

    internal void AddError(string path, string message)
    {
        lock (_errorsGate)
        {
            _errors.Add(new OperationError(path, message));
        }

        _itemsFailed++;
        Raise(nameof(ItemsFailed), nameof(Errors), nameof(StatusText));
    }

    internal void Fail(string message)
    {
        _errorMessage = message;
        _currentItem = null;
        _state = FileOperationState.Failed;
        Raise(nameof(ErrorMessage));
        RaiseStateProperties();
    }

    internal void Finish(FileOperationState state)
    {
        if (IsFinished)
        {
            return;
        }

        _state = state;
        _currentItem = null;
        RaiseStateProperties();
        Raise(nameof(CurrentItem), nameof(Progress), nameof(ProgressText));
    }

    private void RaiseStateProperties()
    {
        Raise(
            nameof(State),
            nameof(StatusText),
            nameof(CanPause),
            nameof(CanCancel),
            nameof(IsPaused),
            nameof(IsFinished),
            nameof(Progress),
            nameof(ProgressText));
    }

    private void ThrottledRaise(params string[] propertyNames)
    {
        var now = Environment.TickCount64;
        if (now - _lastNotifyTick < ProgressNotifyIntervalMs)
        {
            return;
        }

        _lastNotifyTick = now;
        Raise(propertyNames);
    }

    private void Raise(params string[] propertyNames)
    {
        var handler = PropertyChanged;
        if (handler == null)
        {
            return;
        }

        void Invoke()
        {
            foreach (var name in propertyNames)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }

        if (_dispatcher.HasThreadAccess)
        {
            Invoke();
        }
        else
        {
            _dispatcher.Post(Invoke);
        }
    }

    private static string BuildTitle(FileOperationRequest request)
    {
        static string NameOf(string path)
        {
            var ok = PathUtil.TryNormalize(path, out var normalized);
            return PathUtil.GetDisplayName(ok ? normalized : path);
        }

        var count = request.Sources.Count;
        var first = count > 0 ? NameOf(request.Sources[0]) : string.Empty;
        var destination = string.IsNullOrWhiteSpace(request.DestinationDirectory)
            ? string.Empty
            : NameOf(request.DestinationDirectory!);

        return request.Kind switch
        {
            FileOperationKind.Copy => count == 1
                ? $"Копирование «{first}» в «{destination}»"
                : $"Копирование: {Formatting.FormatItems(count)} в «{destination}»",
            FileOperationKind.Move => count == 1
                ? $"Перемещение «{first}» в «{destination}»"
                : $"Перемещение: {Formatting.FormatItems(count)} в «{destination}»",
            FileOperationKind.Delete when request.ToRecycleBin => count == 1
                ? $"Удаление в корзину «{first}»"
                : $"Удаление в корзину: {Formatting.FormatItems(count)}",
            FileOperationKind.Delete => count == 1
                ? $"Удаление «{first}»"
                : $"Удаление: {Formatting.FormatItems(count)}",
            FileOperationKind.Rename when count == 1 => request.NewNames is { Count: > 0 }
                ? $"Переименование «{first}» в «{request.NewNames[0]}»"
                : $"Переименование «{first}»",
            FileOperationKind.Rename => $"Переименование: {Formatting.FormatItems(count)}",
            _ => "Операция"
        };
    }
}

/// <summary>Примитив приостановки: рабочий поток ждёт на Checkpoint, пока пауза не снята.</summary>
internal sealed class PauseGate
{
    private readonly ManualResetEventSlim _resume = new(true);

    public void Pause() => _resume.Reset();

    public void Resume() => _resume.Set();

    public void Wait(CancellationToken cancellationToken)
    {
        if (!_resume.IsSet)
        {
            _resume.Wait(cancellationToken);
        }
    }
}

/// <summary>Интерфейс очереди файловых операций (удобен для ViewModels и тестов).</summary>
public interface IOperationQueue : IDisposable
{
    IReadOnlyList<FileOperation> Operations { get; }

    FileOperation Enqueue(FileOperationRequest request);

    void Pause(Guid id);

    void Resume(Guid id);

    void Cancel(Guid id);

    void CancelAll();

    void ClearFinished();

    /// <summary>Завершается, когда в очереди не осталось незавершённых операций.</summary>
    Task WhenIdleAsync(CancellationToken cancellationToken = default);

    event EventHandler<FileOperation>? OperationAdded;

    event EventHandler<FileOperation>? OperationChanged;
}
