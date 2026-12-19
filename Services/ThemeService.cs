using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace MediaStudio.Services;

public sealed record ThemeOption(string Value, string Label);

/// <summary>Chooses and applies the colour theme: Windows setting, light, dark, or the user's high-contrast theme.</summary>
public static class ThemeService
{
    public const string System = "System";
    public const string Light = "Light";
    public const string Dark = "Dark";

    public static IReadOnlyList<ThemeOption> Options { get; } = new[]
    {
        new ThemeOption(System, "ตามระบบ Windows"),
        new ThemeOption(Light, "สว่าง"),
        new ThemeOption(Dark, "มืด")
    };

    public static string Normalize(string? mode) => mode is Light or Dark ? mode : System;

    /// <summary>Pure decision: Windows high contrast always wins, then an explicit choice, then the Windows app theme.</summary>
    public static string Effective(string? mode, bool systemUsesLightApps, bool highContrast)
    {
        if (highContrast) return "HighContrast";
        return Normalize(mode) switch { Light => "Light", Dark => "Dark", _ => systemUsesLightApps ? "Light" : "Dark" };
    }

    public static bool SystemUsesLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch { return false; }
    }

    public static string CurrentEffective { get; private set; } = "Dark";

    /// <summary>Applies the palette and the control theme. Safe to call repeatedly and without an Application (tests).</summary>
    public static void Apply(string? mode)
    {
        ApplyEffective(Effective(mode, SystemUsesLightApps(), SystemParameters.HighContrast));
    }

    /// <summary>Applies one concrete theme ("Light", "Dark" or "HighContrast"); also used by tests to render every palette.</summary>
    public static void ApplyEffective(string effective)
    {
        var app = Application.Current;
        if (app == null) { CurrentEffective = effective; return; }
        // Replace each palette entry by key in the dictionary that owns it. A keyed replacement notifies every element that
        // looks the key up (existing pages included); swapping a whole merged dictionary does not.
        var target = new ResourceDictionary { Source = new Uri($"pack://application:,,,/MediaStudio;component/Themes/Palette.{effective}.xaml", UriKind.Absolute) };
        var owners = new[] { app.Resources }.Concat(app.Resources.MergedDictionaries).ToList();
        foreach (var key in target.Keys.OfType<string>())
        {
            var owner = owners.FirstOrDefault(d => d.Contains(key) && d[key] is Brush);
            if (owner != null) owner[key] = target[key];
        }
        var wpfTheme = effective switch { "Light" => ApplicationTheme.Light, "HighContrast" => ApplicationTheme.HighContrast, _ => ApplicationTheme.Dark };
        ApplicationThemeManager.Apply(wpfTheme, WindowBackdropType.Mica, updateAccent: false);
        // The accent is the app's own clay colour instead of the Windows accent (high contrast keeps the system colours).
        if (effective != "HighContrast")
            ApplicationAccentColorManager.Apply(effective == "Light" ? Color.FromRgb(0xA1, 0x57, 0x3E) : Color.FromRgb(0xD9, 0x77, 0x57), wpfTheme);
        // WPF-UI swaps its theme dictionary's content, which does not reach pages that already exist. Writing each entry to the
        // application dictionary by key makes every element that looks it up refresh (later writes simply overwrite earlier ones).
        foreach (var themeDictionary in app.Resources.MergedDictionaries.Where(d => d.Source?.OriginalString.Contains("/Resources/Theme/", StringComparison.OrdinalIgnoreCase) == true).ToList())
            foreach (var key in themeDictionary.Keys.Cast<object>().ToList())
                app.Resources[key] = themeDictionary[key];
        CurrentEffective = effective;
    }

    /// <summary>Re-applies the theme when Windows changes its theme or contrast setting while the choice is "follow Windows" (or contrast changes).</summary>
    public static void Watch(Func<string?> currentMode)
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)) return;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Apply(currentMode())));
        };
    }
}
