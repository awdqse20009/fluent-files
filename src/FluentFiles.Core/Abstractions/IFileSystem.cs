using FluentFiles.Core.Models;

namespace FluentFiles.Core.Abstractions;

/// <summary>
/// Слой доступа к файловой системе. Вся логика операций и фильтрации в Core работает
/// только через этот интерфейс, поэтому её можно тестировать на имитации ФС.
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    /// <summary>Возвращает запись для файла/папки или null, если элемент не существует.</summary>
    FileEntry? GetEntry(string path);

    /// <summary>Асинхронно перечисляет содержимое папки (без рекурсии, включая скрытые элементы).</summary>
    Task<IReadOnlyList<FileEntry>> ListAsync(string directory, CancellationToken cancellationToken = default);

    IReadOnlyList<DriveEntry> GetDrives();

    long GetFreeSpace(string path);

    Stream OpenRead(string path);

    /// <summary>Создаёт новый файл (перезаписывая существующий) и открывает его на запись.</summary>
    Stream CreateFile(string path);

    void CreateDirectory(string path);

    void DeleteFile(string path);

    void DeleteDirectory(string path, bool recursive);

    void MoveFile(string sourcePath, string destinationPath, bool overwrite);

    void MoveDirectory(string sourcePath, string destinationPath);

    /// <summary>Отправляет файл или папку в корзину Windows.</summary>
    void MoveToRecycleBin(string path);

    void SetAttributes(string path, FileAttributesFlags attributes);

    void SetLastWriteTime(string path, DateTime lastWriteTime);

    bool IsSameVolume(string path1, string path2);

    string GetTempPath();
}
