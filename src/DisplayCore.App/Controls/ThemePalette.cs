using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace DisplayCore.App.Controls;

internal static class ThemePalette
{
    internal static Brush Brush(FrameworkElement element, string key)
    {
        var theme = new AccessibilitySettings().HighContrast ? "HighContrast"
            : element.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        foreach (var dictionary in Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries)
            if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed)
                && themed is ResourceDictionary resources && resources.TryGetValue(key, out var value)) return (Brush)value;
        return (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
    }
}
