using System.Globalization;

namespace FluentFiles.Core.FileSystem;

public enum FileSystemErrorKind
{
    Unknown,
    AccessDenied,
    NotFound,
    PathTooLong,
    FileInUse,
    NoSpace,
    NetworkUnavailable,
    AlreadyExists,
    InvalidName,
    DirectoryNotEmpty,
    NotSupported,
    IoError
}

/// <summary>Ошибка файловой системы с классификацией и понятным пользователю сообщением.</summary>
public sealed class FileSystemException : Exception
{
    public FileSystemException(FileSystemErrorKind kind, string? path = null, string? message = null, Exception? inner = null)
        : base(message ?? FileErrorMapper.GetUserMessage(kind, path), inner)
    {
        Kind = kind;
        Path = path;
        UserMessage = message ?? FileErrorMapper.GetUserMessage(kind, path);
    }

    public FileSystemErrorKind Kind { get; }

    public string? Path { get; }

    /// <summary>Текст, который можно показывать пользователю без дополнительной обработки.</summary>
    public string UserMessage { get; }
}

/// <summary>Преобразует исключения .NET/Win32 в FileSystemException с понятным сообщением.</summary>
public static class FileErrorMapper
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidName = 123;
    private const int ErrorFileExists = 80;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorHandleDiskFull = 39;
    private const int ErrorNotSameDevice = 17;
    private const int ErrorNotReady = 21;
    private const int ErrorBadNetPath = 53;
    private const int ErrorUnexpNetErr = 59;
    private const int ErrorNetNameDeleted = 64;
    private const int ErrorNetworkAccessDenied = 65;
    private const int ErrorBadNetName = 67;
    private const int ErrorDiskFull = 112;
    private const int ErrorAlreadyExists = 183;
    private const int ErrorFilenameExcedRange = 206;
    private const int ErrorDirNotEmpty = 145;
    private const int ErrorNoNetOrBadPath = 1203;
    private const int ErrorNetworkUnreachable = 1231;

    public static FileSystemException Map(Exception exception, string? path = null)
    {
        if (exception is FileSystemException fse)
        {
            return fse;
        }

        if (exception is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
        {
            return Map(aggregate.InnerExceptions[0], path);
        }

        if (exception is OperationCanceledException)
        {
            throw exception;
        }

        var kind = exception switch
        {
            UnauthorizedAccessException => FileSystemErrorKind.AccessDenied,
            PathTooLongException => FileSystemErrorKind.PathTooLong,
            DirectoryNotFoundException => FileSystemErrorKind.NotFound,
            FileNotFoundException => FileSystemErrorKind.NotFound,
            DriveNotFoundException => FileSystemErrorKind.NetworkUnavailable,
            NotSupportedException => FileSystemErrorKind.NotSupported,
            ArgumentException => FileSystemErrorKind.InvalidName,
            IOException io => MapIo(io),
            _ => FileSystemErrorKind.Unknown
        };

        return new FileSystemException(kind, path, inner: exception);
    }

    private static FileSystemErrorKind MapIo(IOException exception)
    {
        var code = unchecked((uint)exception.HResult) & 0xFFFF;
        return code switch
        {
            ErrorAccessDenied => FileSystemErrorKind.AccessDenied,
            ErrorFileNotFound or ErrorPathNotFound or ErrorNotReady => FileSystemErrorKind.NotFound,
            ErrorSharingViolation or ErrorLockViolation => FileSystemErrorKind.FileInUse,
            ErrorHandleDiskFull or ErrorDiskFull => FileSystemErrorKind.NoSpace,
            ErrorBadNetPath or ErrorUnexpNetErr or ErrorNetNameDeleted or ErrorNetworkAccessDenied
                or ErrorBadNetName or ErrorNoNetOrBadPath or ErrorNetworkUnreachable => FileSystemErrorKind.NetworkUnavailable,
            ErrorFileExists or ErrorAlreadyExists => FileSystemErrorKind.AlreadyExists,
            ErrorFilenameExcedRange => FileSystemErrorKind.PathTooLong,
            ErrorDirNotEmpty => FileSystemErrorKind.DirectoryNotEmpty,
            ErrorInvalidName => FileSystemErrorKind.InvalidName,
            _ => exception.Message.Contains("too long", StringComparison.OrdinalIgnoreCase)
                ? FileSystemErrorKind.PathTooLong
                : FileSystemErrorKind.IoError
        };
    }

    public static string GetUserMessage(FileSystemException exception) => exception.UserMessage;

    public static string GetUserMessage(FileSystemErrorKind kind, string? path)
    {
        var hasPath = !string.IsNullOrWhiteSpace(path);
        var p = hasPath ? $"«{path}»" : string.Empty;

        return kind switch
        {
            FileSystemErrorKind.AccessDenied => hasPath
                ? $"Нет доступа к {p}. Проверьте разрешения на папку или запустите приложение от имени администратора."
                : "Нет доступа. Проверьте разрешения на папку или запустите приложение от имени администратора.",
            FileSystemErrorKind.NotFound => hasPath
                ? $"Элемент {p} не найден. Возможно, он был перемещён, переименован или удалён."
                : "Элемент не найден. Возможно, он был перемещён, переименован или удалён.",
            FileSystemErrorKind.PathTooLong => hasPath
                ? $"Слишком длинный путь: {p}. Сократите имя файла или глубину вложенности папок."
                : "Слишком длинный путь. Сократите имя файла или глубину вложенности папок.",
            FileSystemErrorKind.FileInUse => hasPath
                ? $"Файл {p} используется другой программой. Закройте её и повторите попытку."
                : "Файл используется другой программой. Закройте её и повторите попытку.",
            FileSystemErrorKind.NoSpace => hasPath
                ? $"Недостаточно места на диске для сохранения {p}."
                : "Недостаточно места на диске.",
            FileSystemErrorKind.NetworkUnavailable => hasPath
                ? $"Сетевой ресурс {p} недоступен. Проверьте подключение к сети и имя сервера."
                : "Сетевой ресурс недоступен. Проверьте подключение к сети.",
            FileSystemErrorKind.AlreadyExists => hasPath
                ? $"Элемент {p} уже существует."
                : "Элемент с таким именем уже существует.",
            FileSystemErrorKind.InvalidName => hasPath
                ? $"Недопустимое имя или путь: {p}."
                : "Недопустимое имя или путь.",
            FileSystemErrorKind.DirectoryNotEmpty => hasPath
                ? $"Папка {p} не пуста."
                : "Папка не пуста.",
            FileSystemErrorKind.NotSupported => hasPath
                ? $"Операция не поддерживается для {p}."
                : "Операция не поддерживается.",
            FileSystemErrorKind.IoError => hasPath
                ? $"Ошибка ввода-вывода при обращении к {p}."
                : "Ошибка ввода-вывода.",
            _ => hasPath
                ? $"Не удалось выполнить операцию с {p}."
                : "Не удалось выполнить операцию."
        };
    }

    /// <summary>Форматирует дату для колонки «Дата изменения».</summary>
    public static string FormatDate(DateTime value) =>
        value.ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
}
