using FluentFiles.Core.Models;
using FluentFiles.Core.Services;
using Xunit;

namespace FluentFiles.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _directory;

    public SettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "FluentFilesTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временная папка могла остаться занятой — это не влияет на результат теста.
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaultsWithAllHotkeys()
    {
        var store = new SettingsStore(Path.Combine(_directory, "settings.json"));
        var settings = store.Load();

        Assert.Equal("System", settings.Theme);
        Assert.Equal("Details", settings.ViewMode);
        Assert.Equal("Name", settings.SortField);
        Assert.False(settings.ShowHidden);
        Assert.True(settings.RestoreTabs);
        foreach (var (command, gesture) in HotkeyMap.CreateDefaults())
        {
            Assert.Equal(gesture, settings.Hotkeys[command]);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsValues_AndNormalizesHotkeys()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new SettingsStore(path);
        var settings = store.Load();
        settings.Theme = "Dark";
        settings.ShowHidden = true;
        settings.ShowExtensions = true;
        settings.ViewMode = "Tiles";
        settings.SortField = "Size";
        settings.SortDescending = true;
        settings.GroupField = "Modified";
        settings.DualPane = true;
        settings.PinnedFolders.Add(@"C:\Work");
        settings.PinnedFolders.Add(@"c:\work");
        settings.Hotkeys[HotkeyCommands.NewTab] = "ctrl + alt + n";

        Assert.True(store.Save(settings));

        var loaded = new SettingsStore(path).Load();
        Assert.Equal("Dark", loaded.Theme);
        Assert.True(loaded.ShowHidden);
        Assert.True(loaded.ShowExtensions);
        Assert.Equal("Tiles", loaded.ViewMode);
        Assert.Equal("Size", loaded.SortField);
        Assert.True(loaded.SortDescending);
        Assert.Equal("Modified", loaded.GroupField);
        Assert.True(loaded.DualPane);
        Assert.Equal(new[] { @"C:\Work" }, loaded.PinnedFolders.ToArray());
        Assert.Equal("Ctrl+Alt+N", loaded.Hotkeys[HotkeyCommands.NewTab]);

        var json = File.ReadAllText(path);
        Assert.Contains("\"Theme\": \"Dark\"", json);
        Assert.Contains(@"C:\\Work", json);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Load_CorruptFile_ReturnsDefaultsAndCreatesBackup()
    {
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, "{ это не json ");

        var settings = new SettingsStore(path).Load();

        Assert.Equal("System", settings.Theme);
        Assert.True(File.Exists(path + ".corrupt"));
    }

    [Fact]
    public void Normalize_FixesInvalidValues_AndMergesMissingHotkeys()
    {
        var settings = new AppSettings
        {
            Theme = "Neon",
            ViewMode = "Grid",
            SortField = "bogus",
            GroupField = "wat",
            PinnedFolders = new List<string> { @"C:\A", @"c:\a", "", "  " },
            Hotkeys = new Dictionary<string, string>
            {
                [HotkeyCommands.NewTab] = "Ctrl+Nope",
                [HotkeyCommands.Copy] = "ctrl+c"
            }
        };

        SettingsStore.Normalize(settings);

        Assert.Equal("System", settings.Theme);
        Assert.Equal("Details", settings.ViewMode);
        Assert.Equal("Name", settings.SortField);
        Assert.Equal("None", settings.GroupField);
        Assert.Equal(new[] { @"C:\A" }, settings.PinnedFolders.ToArray());
        Assert.Equal("Ctrl+T", settings.Hotkeys[HotkeyCommands.NewTab]);
        Assert.Equal("Ctrl+C", settings.Hotkeys[HotkeyCommands.Copy]);
        Assert.True(settings.Hotkeys.ContainsKey(HotkeyCommands.Paste));
    }

    [Fact]
    public void SessionStore_RoundTripsTabsAndWindow()
    {
        var path = Path.Combine(_directory, "session.json");
        var store = new SessionStore(path);
        var session = new SessionState
        {
            ActiveTabIndex = 1,
            WindowX = 100,
            WindowY = 80,
            WindowWidth = 1400,
            WindowHeight = 900,
            IsMaximized = true,
            Tabs =
            {
                new SessionTab { Left = @"C:\Work", Right = @"D:\Backup", DualPane = true, ActivePane = 1 },
                new SessionTab { Left = "shell:Home" }
            }
        };

        Assert.True(store.Save(session));

        var loaded = new SessionStore(path).Load();
        Assert.Equal(1, loaded.ActiveTabIndex);
        Assert.Equal(1400, loaded.WindowWidth);
        Assert.True(loaded.IsMaximized);
        Assert.Equal(2, loaded.Tabs.Count);
        Assert.Equal(@"C:\Work", loaded.Tabs[0].Left);
        Assert.Equal(@"D:\Backup", loaded.Tabs[0].Right);
        Assert.True(loaded.Tabs[0].DualPane);
        Assert.Equal("shell:Home", loaded.Tabs[1].Left);
    }

    [Fact]
    public void SessionStore_InvalidDimensions_AreFixed()
    {
        var path = Path.Combine(_directory, "session.json");
        File.WriteAllText(path, "{\"WindowWidth\": 10, \"WindowHeight\": 5}");

        var session = new SessionStore(path).Load();

        Assert.Equal(1280, session.WindowWidth);
        Assert.Equal(820, session.WindowHeight);
    }

    [Fact]
    public void FileLogger_WritesLevelsExceptionAndIsThreadSafe()
    {
        using (var logger = new FileLogger(_directory))
        {
            logger.Info("started");
            logger.Warn("careful", new InvalidOperationException("boom"));
            logger.Error("failed");
            Parallel.For(0, 300, i => logger.Info($"parallel {i}"));
        }

        var file = Assert.Single(Directory.GetFiles(_directory, "app-*.log"));
        var text = File.ReadAllText(file);
        Assert.Contains("[INFO] started", text);
        Assert.Contains("[WARN] careful", text);
        Assert.Contains("InvalidOperationException: boom", text);
        Assert.Contains("[ERROR] failed", text);
        var parallelLines = text.Split('\n').Count(line => line.Contains("] [INFO] parallel "));
        Assert.Equal(300, parallelLines);
    }
}

public class HotkeyMapTests
{
    [Theory]
    [InlineData("ctrl + shift + n", "Ctrl+Shift+N")]
    [InlineData("SHIFT+DELETE", "Shift+Delete")]
    [InlineData("alt + up", "Alt+Up")]
    [InlineData("F4", "F4")]
    [InlineData("ctrl+1", "Ctrl+1")]
    [InlineData("Control+Alt+Backspace", "Ctrl+Alt+Back")]
    [InlineData("Win+E", "Win+E")]
    public void TryNormalize_FormatsGestures(string input, string expected)
    {
        Assert.True(HotkeyMap.TryNormalize(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+Nope")]
    [InlineData("A+B")]
    [InlineData("F25")]
    [InlineData("Ctrl+Shift+F0")]
    public void TryNormalize_RejectsInvalidGestures(string input)
    {
        Assert.False(HotkeyMap.TryNormalize(input, out _));
    }

    [Fact]
    public void Defaults_AreAlreadyNormalized()
    {
        foreach (var (command, gesture) in HotkeyMap.CreateDefaults())
        {
            Assert.True(HotkeyMap.TryNormalize(gesture, out var normalized), $"Команда {command}: «{gesture}» не разобрана.");
            Assert.Equal(gesture, normalized);
        }
    }

    [Fact]
    public void TryParseGesture_ExposesModifiersAndKey()
    {
        Assert.True(HotkeyMap.TryParseGesture("Alt+Enter", out var gesture));
        Assert.True(gesture.Alt);
        Assert.False(gesture.Ctrl);
        Assert.Equal("Enter", gesture.Key);
        Assert.Equal("Alt+Enter", HotkeyMap.FormatGesture(gesture));
    }

    [Fact]
    public void AllCommandsInDefaults_HaveDisplayNames()
    {
        var defaults = HotkeyMap.CreateDefaults();
        foreach (var (command, _) in HotkeyCommands.All)
        {
            Assert.True(defaults.ContainsKey(command), $"Для команды {command} нет горячей клавиши по умолчанию.");
        }
    }
}
