using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentFiles.App.Helpers;

/// <summary>Безопасное получение кисти темы с запасным цветом (на случай отсутствия ключа ресурса).</summary>
public static class ThemeBrushes
{
    public static Brush Get(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources != null
                && Application.Current.Resources.TryGetValue(key, out var value)
                && value is Brush brush)
            {
                return brush;
            }
        }
        catch (Exception)
        {
            // Используем запасной цвет.
        }

        return new SolidColorBrush(fallback);
    }
}
