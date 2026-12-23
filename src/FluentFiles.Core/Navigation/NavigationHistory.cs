namespace FluentFiles.Core.Navigation;

/// <summary>История переходов «назад / вперёд» с ограничением глубины.</summary>
public sealed class NavigationHistory<T>
    where T : notnull
{
    private readonly List<T> _back = new();
    private readonly List<T> _forward = new();
    private readonly int _capacity;

    public NavigationHistory(int capacity = 100)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    public T? Current { get; private set; }

    public bool HasCurrent => Current is not null;

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Стек «назад»: последний элемент — ближайший предыдущий.</summary>
    public IReadOnlyList<T> BackEntries => _back;

    /// <summary>Стек «вперёд»: последний элемент — ближайший следующий.</summary>
    public IReadOnlyList<T> ForwardEntries => _forward;

    public event EventHandler? Changed;

    /// <summary>Переход на новое место. Повторный переход туда же игнорируется.</summary>
    public bool Navigate(T entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (Current is not null && EqualityComparer<T>.Default.Equals(Current, entry))
        {
            return false;
        }

        if (Current is not null)
        {
            _back.Add(Current);
            if (_back.Count > _capacity)
            {
                _back.RemoveAt(0);
            }
        }

        Current = entry;
        _forward.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool GoBack()
    {
        if (_back.Count == 0)
        {
            return false;
        }

        if (Current is not null)
        {
            _forward.Add(Current);
        }

        var index = _back.Count - 1;
        Current = _back[index];
        _back.RemoveAt(index);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool GoForward()
    {
        if (_forward.Count == 0)
        {
            return false;
        }

        if (Current is not null)
        {
            _back.Add(Current);
            if (_back.Count > _capacity)
            {
                _back.RemoveAt(0);
            }
        }

        var index = _forward.Count - 1;
        Current = _forward[index];
        _forward.RemoveAt(index);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Задаёт текущее место без добавления в историю (например, при старте).</summary>
    public void Reset(T entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _back.Clear();
        _forward.Clear();
        Current = entry;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _back.Clear();
        _forward.Clear();
        Current = default;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
