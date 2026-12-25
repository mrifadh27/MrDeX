using System.Windows;
using Microsoft.Win32;
using MrDeX.Core.Settings;

namespace MrDeX.App.Services;

/// <summary>Switches the colour set (resource dictionary 0 of the application) between light and dark, optionally following Windows.</summary>
public static class ThemeManager
{
    private static ThemeChoice _choice = ThemeChoice.System;

    public static void Apply(ThemeChoice choice)
    {
        _choice = choice;
        var dark = choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => WindowsPrefersDark(),
        };
        var source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative);
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var replacement = new ResourceDictionary { Source = source };
        if (dictionaries.Count > 0)
        {
            dictionaries[0] = replacement;
        }
        else
        {
            dictionaries.Add(replacement);
        }
    }

    public static void StartFollowingWindows()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (_choice == ThemeChoice.System && e.Category == UserPreferenceCategory.General)
            {
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(ThemeChoice.System));
            }
        };
    }

    private static bool WindowsPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
