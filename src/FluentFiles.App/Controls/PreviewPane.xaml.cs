using System.Text;
using FluentFiles.App.Services;
using FluentFiles.App.ViewModels;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Filtering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace FluentFiles.App.Controls;

/// <summary>
/// Область предпросмотра справа: изображения, текст (первые 64 КБ), первая страница PDF (Windows.Data.Pdf).
/// </summary>
public sealed partial class PreviewPane : UserControl
{
    private const int MaxTextBytes = 64 * 1024;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "log", "json", "xml", "csv", "tsv", "ini", "cfg", "conf", "yaml", "yml",
        "cs", "csproj", "sln", "rs", "toml", "js", "ts", "css", "html", "htm", "ps1", "bat", "cmd",
        "sh", "py", "c", "h", "cpp", "hpp", "java", "go", "sql", "gitignore", "editorconfig", "props", "targets", "xaml"
    };

    private readonly AppServices _services;
    private CancellationTokenSource? _cts;
    private FileItemViewModel? _current;

    public PreviewPane(AppServices services)
    {
        _services = services;
        InitializeComponent();
    }

    public void Show(FileItemViewModel? item)
    {
        if (item != null && ReferenceEquals(item, _current))
        {
            return;
        }

        _current = item;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = PreviewAsync(item, _cts.Token);
    }

    public void Clear()
    {
        _current = null;
        _cts?.Cancel();
        Reset();
        TitleText.Text = "Предпросмотр";
        MessageText.Text = "Выберите файл для предпросмотра.";
        MessageText.Visibility = Visibility.Visible;
    }

    private void Reset()
    {
        ImagePreview.Source = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        TextPreview.Text = string.Empty;
        TextScroll.Visibility = Visibility.Collapsed;
        MessageText.Text = string.Empty;
        MessageText.Visibility = Visibility.Collapsed;
        DetailsText.Text = string.Empty;
        LoadingRing.IsActive = false;
        LoadingRing.Visibility = Visibility.Collapsed;
    }

    private async Task PreviewAsync(FileItemViewModel? item, CancellationToken ct)
    {
        Reset();

        if (item == null)
        {
            TitleText.Text = "Предпросмотр";
            MessageText.Text = "Выберите файл для предпросмотра.";
            MessageText.Visibility = Visibility.Visible;
            return;
        }

        TitleText.Text = item.Name;

        if (item.IsDirectory || item.Drive != null || item.RecycleItem != null)
        {
            MessageText.Text = item.IsDirectory ? "Предпросмотр папок недоступен." : "Предпросмотр этого элемента недоступен.";
            MessageText.Visibility = Visibility.Visible;
            DetailsText.Text = item.IsDirectory ? item.FullPath : item.ToolTipText;
            return;
        }

        var path = item.FullPath;
        LoadingRing.Visibility = Visibility.Visible;
        LoadingRing.IsActive = true;

        try
        {
            var extension = item.Entry.Extension.ToLowerInvariant();

            if (FileFilterEngine.IsImage(extension))
            {
                var bitmap = new BitmapImage { DecodePixelWidth = 720 };
                using (var stream = await Task.Run(() => _services.FileSystem.OpenRead(path), ct))
                {
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream()).AsTask(ct);
                }

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                ImagePreview.Source = bitmap;
                ImagePreview.Visibility = Visibility.Visible;
                DetailsText.Text = BuildDetails(item);
            }
            else if (extension == ".pdf")
            {
                var bitmap = await RenderPdfFirstPageAsync(path, ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (bitmap != null)
                {
                    ImagePreview.Source = bitmap;
                    ImagePreview.Visibility = Visibility.Visible;
                    DetailsText.Text = BuildDetails(item) + "\nПоказана первая страница документа.";
                }
                else
                {
                    MessageText.Text = "Не удалось отобразить PDF-документ.";
                    MessageText.Visibility = Visibility.Visible;
                }
            }
            else if (IsTextLike(extension))
            {
                var (text, truncated, isBinary) = await ReadTextPreviewAsync(path, ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (isBinary)
                {
                    MessageText.Text = "Файл выглядит двоичным — текстовый предпросмотр недоступен.";
                    MessageText.Visibility = Visibility.Visible;
                }
                else
                {
                    TextPreview.Text = text;
                    TextScroll.Visibility = Visibility.Visible;
                    DetailsText.Text = BuildDetails(item) + (truncated ? "\nПоказаны первые 64 КБ." : string.Empty);
                }
            }
            else
            {
                MessageText.Text = "Предпросмотр файлов этого типа недоступен.\nПоддерживаются изображения, текст и PDF.";
                MessageText.Visibility = Visibility.Visible;
                DetailsText.Text = BuildDetails(item);
            }
        }
        catch (OperationCanceledException)
        {
            // Выбран другой элемент.
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var mapped = ex as FileSystemException ?? FileErrorMapper.Map(ex, path);
            MessageText.Text = mapped.UserMessage;
            MessageText.Visibility = Visibility.Visible;
            _services.Logger.Warn($"Не удалось построить предпросмотр «{path}».", ex);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static bool IsTextLike(string extension)
    {
        var ext = extension.TrimStart('.');
        return ext.Length > 0 && TextExtensions.Contains(ext);
    }

    private static string BuildDetails(FileItemViewModel item) =>
        $"{item.TypeText}  •  {Formatting.FormatSize(item.Entry.Size)}" +
        (item.Entry.Modified == DateTime.MinValue ? string.Empty : $"\nИзменён: {Formatting.FormatDate(item.Entry.Modified)}");

    private async Task<(string Text, bool Truncated, bool IsBinary)> ReadTextPreviewAsync(string path, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            using var stream = _services.FileSystem.OpenRead(path);
            var buffer = new byte[MaxTextBytes];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += read;
            }

            var truncated = stream.ReadByte() >= 0;
            var span = buffer.AsSpan(0, total);
            var sample = Math.Min(total, 4096);
            for (var i = 0; i < sample; i++)
            {
                if (span[i] == 0)
                {
                    return (string.Empty, truncated, true);
                }
            }

            string text;
            if (total >= 2 && span[0] == 0xFF && span[1] == 0xFE)
            {
                text = Encoding.Unicode.GetString(buffer, 2, Math.Max(0, total - 2));
            }
            else if (total >= 2 && span[0] == 0xFE && span[1] == 0xFF)
            {
                text = Encoding.BigEndianUnicode.GetString(buffer, 2, Math.Max(0, total - 2));
            }
            else
            {
                text = Encoding.UTF8.GetString(span);
            }

            const int maxChars = 40_000;
            if (text.Length > maxChars)
            {
                text = text[..maxChars];
                truncated = true;
            }

            return (text, truncated, false);
        }, ct);
    }

    private static async Task<BitmapImage?> RenderPdfFirstPageAsync(string path, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct);
        var document = await PdfDocument.LoadFromFileAsync(file).AsTask(ct);
        if (document.PageCount == 0)
        {
            return null;
        }

        using var page = document.GetPage(0);
        using var stream = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream).AsTask(ct);
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream).AsTask(ct);
        return bitmap;
    }
}
