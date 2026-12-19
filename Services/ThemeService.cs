using System.Linq;
using System.Windows;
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
        var merged = app.Resources.MergedDictionaries;
        var index = merged.ToList().FindIndex(d => d.Source != null && d.Source.OriginalString.Contains("Palette.", StringComparison.OrdinalIgnoreCase));
        var uri = new Uri($"pack://application:,,,/MediaStudio;component/Themes/Palette.{effective}.xaml", UriKind.Absolute);
        if (index >= 0 && merged[index].Source != uri) merged[index] = new ResourceDictionary { Source = uri };
        else if (index < 0) merged.Add(new ResourceDictionary { Source = uri });
        ApplicationThemeManager.Apply(effective switch { "Light" => ApplicationTheme.Light, "HighContrast" => ApplicationTheme.HighContrast, _ => ApplicationTheme.Dark },
            WindowBackdropType.Mica, updateAccent: true);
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
