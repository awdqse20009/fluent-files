namespace FluentFiles.Core.Services;

/// <summary>Идентификаторы команд, для которых можно настроить горячие клавиши.</summary>
public static class HotkeyCommands
{
    public const string NewTab = "NewTab";
    public const string CloseTab = "CloseTab";
    public const string ReopenTab = "ReopenTab";
    public const string NewFolder = "NewFolder";
    public const string Rename = "Rename";
    public const string Delete = "Delete";
    public const string PermanentDelete = "PermanentDelete";
    public const string Copy = "Copy";
    public const string Cut = "Cut";
    public const string Paste = "Paste";
    public const string SelectAll = "SelectAll";
    public const string Refresh = "Refresh";
    public const string Up = "Up";
    public const string Back = "Back";
    public const string Forward = "Forward";
    public const string FocusAddress = "FocusAddress";
    public const string Search = "Search";
    public const string Properties = "Properties";
    public const string CopyPath = "CopyPath";
    public const string OpenTerminal = "OpenTerminal";
    public const string ToggleDualPane = "ToggleDualPane";
    public const string TogglePreview = "TogglePreview";
    public const string BulkRename = "BulkRename";
    public const string History = "History";
    public const string ViewDetails = "ViewDetails";
    public const string ViewList = "ViewList";
    public const string ViewLargeIcons = "ViewLargeIcons";
    public const string ViewTiles = "ViewTiles";

    public static readonly IReadOnlyList<(string Command, string DisplayName)> All = new[]
    {
        (NewTab, "Новая вкладка"),
        (CloseTab, "Закрыть вкладку"),
        (ReopenTab, "Открыть закрытую вкладку"),
        (NewFolder, "Создать папку"),
        (Rename, "Переименовать"),
        (Delete, "Удалить в корзину"),
        (PermanentDelete, "Удалить безвозвратно"),
        (Copy, "Копировать"),
        (Cut, "Вырезать"),
        (Paste, "Вставить"),
        (SelectAll, "Выделить всё"),
        (Refresh, "Обновить"),
        (Up, "Вверх на уровень"),
        (Back, "Назад"),
        (Forward, "Вперёд"),
        (FocusAddress, "Перейти к адресной строке"),
        (Search, "Поиск"),
        (Properties, "Свойства"),
        (CopyPath, "Копировать путь"),
        (OpenTerminal, "Открыть терминал"),
        (ToggleDualPane, "Две панели"),
        (TogglePreview, "Область предпросмотра"),
        (BulkRename, "Массовое переименование"),
        (History, "История переходов"),
        (ViewDetails, "Вид: таблица"),
        (ViewList, "Вид: список"),
        (ViewLargeIcons, "Вид: крупные значки"),
        (ViewTiles, "Вид: плитка")
    };
}

public sealed record HotkeyGesture(string Key, bool Ctrl, bool Alt, bool Shift, bool Win);

/// <summary>Разбор и нормализация строк горячих клавиш: «ctrl + shift + n» → «Ctrl+Shift+N».</summary>
public static class HotkeyMap
{
    private static readonly HashSet<string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Delete", "Enter", "Back", "Tab", "Escape", "Space", "Up", "Down", "Left", "Right",
        "Home", "End", "PageUp", "PageDown", "Insert"
    };

    public static Dictionary<string, string> CreateDefaults() => new(StringComparer.Ordinal)
    {
        [HotkeyCommands.NewTab] = "Ctrl+T",
        [HotkeyCommands.CloseTab] = "Ctrl+W",
        [HotkeyCommands.ReopenTab] = "Ctrl+Shift+T",
        [HotkeyCommands.NewFolder] = "Ctrl+Shift+N",
        [HotkeyCommands.Rename] = "F2",
        [HotkeyCommands.Delete] = "Delete",
        [HotkeyCommands.PermanentDelete] = "Shift+Delete",
        [HotkeyCommands.Copy] = "Ctrl+C",
        [HotkeyCommands.Cut] = "Ctrl+X",
        [HotkeyCommands.Paste] = "Ctrl+V",
        [HotkeyCommands.SelectAll] = "Ctrl+A",
        [HotkeyCommands.Refresh] = "F5",
        [HotkeyCommands.Up] = "Alt+Up",
        [HotkeyCommands.Back] = "Alt+Left",
        [HotkeyCommands.Forward] = "Alt+Right",
        [HotkeyCommands.FocusAddress] = "Ctrl+L",
        [HotkeyCommands.Search] = "Ctrl+F",
        [HotkeyCommands.Properties] = "Alt+Enter",
        [HotkeyCommands.CopyPath] = "Ctrl+Shift+C",
        [HotkeyCommands.OpenTerminal] = "Ctrl+Alt+T",
        [HotkeyCommands.ToggleDualPane] = "Ctrl+Shift+D",
        [HotkeyCommands.TogglePreview] = "Alt+P",
        [HotkeyCommands.BulkRename] = "F4",
        [HotkeyCommands.History] = "Ctrl+H",
        [HotkeyCommands.ViewDetails] = "Ctrl+Shift+1",
        [HotkeyCommands.ViewList] = "Ctrl+Shift+2",
        [HotkeyCommands.ViewLargeIcons] = "Ctrl+Shift+3",
        [HotkeyCommands.ViewTiles] = "Ctrl+Shift+4"
    };

    public static bool TryNormalize(string? gesture, out string normalized)
    {
        if (TryParseGesture(gesture, out var parsed))
        {
            normalized = FormatGesture(parsed);
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    public static bool TryParseGesture(string? gesture, out HotkeyGesture parsed)
    {
        parsed = new HotkeyGesture(string.Empty, false, false, false, false);

        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        var parts = gesture.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var ctrl = false;
        var alt = false;
        var shift = false;
        var win = false;
        string? key = null;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    ctrl = true;
                    break;
                case "alt":
                    alt = true;
                    break;
                case "shift":
                    shift = true;
                    break;
                case "win":
                case "windows":
                    win = true;
                    break;
                default:
                    if (key != null)
                    {
                        return false;
                    }

                    key = CanonicalizeKey(part);
                    if (key == null)
                    {
                        return false;
                    }

                    break;
            }
        }

        if (key == null)
        {
            return false;
        }

        parsed = new HotkeyGesture(key, ctrl, alt, shift, win);
        return true;
    }

    public static string FormatGesture(HotkeyGesture gesture)
    {
        var parts = new List<string>(5);
        if (gesture.Ctrl)
        {
            parts.Add("Ctrl");
        }

        if (gesture.Alt)
        {
            parts.Add("Alt");
        }

        if (gesture.Shift)
        {
            parts.Add("Shift");
        }

        if (gesture.Win)
        {
            parts.Add("Win");
        }

        var key = gesture.Key.StartsWith("Number", StringComparison.Ordinal) && gesture.Key.Length == 7
            ? gesture.Key[6..]
            : gesture.Key;
        parts.Add(key);
        return string.Join("+", parts);
    }

    private static string? CanonicalizeKey(string key)
    {
        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                return ch.ToString();
            }

            if (ch is >= '0' and <= '9')
            {
                return "Number" + ch;
            }

            return null;
        }

        if (key.Length >= 2 && (key[0] == 'F' || key[0] == 'f') && int.TryParse(key[1..], out var fn) && fn is >= 1 and <= 24)
        {
            return "F" + fn;
        }

        return key.ToLowerInvariant() switch
        {
            "backspace" or "back" => "Back",
            "esc" or "escape" => "Escape",
            "del" or "delete" => "Delete",
            "return" or "enter" => "Enter",
            "space" or "spacebar" => "Space",
            "ins" or "insert" => "Insert",
            "pageup" or "pgup" => "PageUp",
            "pagedown" or "pgdn" => "PageDown",
            "up" or "down" or "left" or "right" or "home" or "end" or "tab" => char.ToUpperInvariant(key[0]) + key[1..].ToLowerInvariant(),
            _ => null
        };
    }
}
