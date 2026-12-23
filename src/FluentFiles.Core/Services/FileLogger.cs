using System.Text;
using FluentFiles.Core.Abstractions;

namespace FluentFiles.Core.Services;

/// <summary>Простой потокобезопасный файловый логгер с суточной ротацией: app-YYYYMMDD.log.</summary>
public sealed class FileLogger : IAppLogger, IDisposable
{
    private readonly string _directory;
    private readonly string _filePrefix;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateTime _currentDate;

    public FileLogger(string directory, string filePrefix = "app")
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Каталог журнала не указан.", nameof(directory));
        }

        _directory = directory;
        _filePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "app" : filePrefix;
        Directory.CreateDirectory(_directory);
    }

    public string LogDirectory => _directory;

    public string CurrentLogFile
    {
        get
        {
            lock (_gate)
            {
                return GetLogPath(DateTime.Now);
            }
        }
    }

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message, Exception? exception = null) => Write("WARN", message, exception);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void Write(string level, string message, Exception? exception)
    {
        var now = DateTime.Now;
        lock (_gate)
        {
            try
            {
                EnsureWriter(now);
                _writer!.WriteLine($"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}");
                if (exception != null)
                {
                    _writer.WriteLine(exception.ToString());
                }
            }
            catch (Exception)
            {
                // Логгер не должен ронять приложение из-за ошибок диска.
            }
        }
    }

    private void EnsureWriter(DateTime now)
    {
        if (_writer != null && _currentDate == now.Date)
        {
            return;
        }

        _writer?.Dispose();
        _currentDate = now.Date;
        var path = GetLogPath(now);
        Directory.CreateDirectory(_directory);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
    }

    private string GetLogPath(DateTime date) => Path.Combine(_directory, $"{_filePrefix}-{date:yyyyMMdd}.log");
}
