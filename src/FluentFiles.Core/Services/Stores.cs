using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.Filtering;
using FluentFiles.Core.Models;

namespace FluentFiles.Core.Services;

/// <summary>Потокобезопасное JSON-хранилище с атомарной записью (через .tmp) и резервной копией повреждённого файла.</summary>
public sealed class JsonFileStore<T>
    where T : class, new()
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly string _path;
    private readonly IAppLogger _logger;
    private readonly object _gate = new();

    public JsonFileStore(string path, IAppLogger? logger = null)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _logger = logger ?? NullLogger.Instance;
    }

    public string FilePath => _path;

    public T Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return new T();
                }

                var json = File.ReadAllText(_path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new T();
                }

                return JsonSerializer.Deserialize<T>(json, SerializerOptions) ?? new T();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.Warn($"Не удалось прочитать «{_path}». Используются значения по умолчанию.", ex);
                BackupCorruptFile();
                return new T();
            }
        }
    }

    public bool Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            try
            {
                var directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(value, SerializerOptions);
                var tempPath = _path + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                File.Move(tempPath, _path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.Error($"Не удалось сохранить «{_path}».", ex);
                return false;
            }
        }
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Copy(_path, _path + ".corrupt", overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось сохранить резервную копию повреждённого файла «{_path}».", ex);
        }
    }
}

/// <summary>Загрузка/сохранение настроек с проверкой допустимых значений.</summary>
public sealed class SettingsStore
{
    private readonly JsonFileStore<AppSettings> _store;

    public SettingsStore(string filePath, IAppLogger? logger = null)
    {
        _store = new JsonFileStore<AppSettings>(filePath, logger);
    }

    public string FilePath => _store.FilePath;

    public AppSettings Load()
    {
        var settings = _store.Load();
        Normalize(settings);
        return settings;
    }

    public bool Save(AppSettings settings)
    {
        Normalize(settings);
        return _store.Save(settings);
    }

    public static void Normalize(AppSettings settings)
    {
        if (settings.Theme is not ("System" or "Light" or "Dark"))
        {
            settings.Theme = "System";
        }

        if (settings.ViewMode is not ("Details" or "List" or "LargeIcons" or "Tiles"))
        {
            settings.ViewMode = "Details";
        }

        if (!Enum.TryParse<SortField>(settings.SortField, ignoreCase: true, out _))
        {
            settings.SortField = nameof(SortField.Name);
        }
        else
        {
            settings.SortField = Enum.Parse<SortField>(settings.SortField, ignoreCase: true).ToString();
        }

        if (!Enum.TryParse<GroupField>(settings.GroupField, ignoreCase: true, out _))
        {
            settings.GroupField = nameof(GroupField.None);
        }
        else
        {
            settings.GroupField = Enum.Parse<GroupField>(settings.GroupField, ignoreCase: true).ToString();
        }

        settings.PinnedFolders = (settings.PinnedFolders ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        settings.RecentLocations = (settings.RecentLocations ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();

        var defaults = HotkeyMap.CreateDefaults();
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (command, defaultGesture) in defaults)
        {
            if (settings.Hotkeys != null
                && settings.Hotkeys.TryGetValue(command, out var custom)
                && HotkeyMap.TryNormalize(custom, out var normalized))
            {
                merged[command] = normalized;
            }
            else
            {
                merged[command] = defaultGesture;
            }
        }

        settings.Hotkeys = merged;
    }
}

public sealed class SessionStore
{
    private readonly JsonFileStore<SessionState> _store;

    public SessionStore(string filePath, IAppLogger? logger = null)
    {
        _store = new JsonFileStore<SessionState>(filePath, logger);
    }

    public string FilePath => _store.FilePath;

    public SessionState Load()
    {
        var session = _store.Load();
        session.Tabs ??= new List<SessionTab>();
        session.Tabs = session.Tabs.Where(t => t != null).Take(50).ToList();
        if (session.WindowWidth < 400)
        {
            session.WindowWidth = 1280;
        }

        if (session.WindowHeight < 300)
        {
            session.WindowHeight = 820;
        }

        return session;
    }

    public bool Save(SessionState session) => _store.Save(session);
}
