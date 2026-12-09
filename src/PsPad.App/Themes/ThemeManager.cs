using System;
using System.Windows;
using PsPad.App.Models;

namespace PsPad.App.Themes
{
    public static class ThemeManager
    {
        public static AppThemeKind CurrentTheme { get; private set; } = AppThemeKind.Dark;

        public static void ApplyTheme(AppThemeKind theme)
        {
            CurrentTheme = theme;
            var uriStr = theme switch
            {
                AppThemeKind.Light => "Themes/LightTheme.xaml",
                AppThemeKind.ClassicIse => "Themes/ClassicIseTheme.xaml",
                _ => "Themes/DarkTheme.xaml"
            };

            var dict = new ResourceDictionary
            {
                Source = new Uri(uriStr, UriKind.Relative)
            };

            var merged = Application.Current.Resources.MergedDictionaries;
            // Replace first theme dictionary if present, otherwise insert at 0
            if (merged.Count > 0 && merged[0].Source != null && merged[0].Source.OriginalString.StartsWith("Themes/", StringComparison.OrdinalIgnoreCase))
            {
                merged[0] = dict;
            }
            else
            {
                merged.Insert(0, dict);
            }
        }

        public static string GetMonacoThemeName(AppThemeKind theme) => theme switch
        {
            AppThemeKind.Light => "pspad-light",
            AppThemeKind.ClassicIse => "pspad-ise",
            _ => "pspad-dark"
        };
    }
}
