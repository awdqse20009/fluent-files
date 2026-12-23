namespace FluentFiles.Core.Abstractions;

/// <summary>Абстракция диспетчера UI-потока. Нужна, чтобы очередь операций уведомляла UI безопасно.</summary>
public interface IDispatcher
{
    bool HasThreadAccess { get; }
    void Post(Action action);
}

/// <summary>Синхронный диспетчер для тестов и консольных сценариев.</summary>
public sealed class ImmediateDispatcher : IDispatcher
{
    public static readonly ImmediateDispatcher Instance = new();

    public bool HasThreadAccess => true;

    public void Post(Action action) => action();
}
