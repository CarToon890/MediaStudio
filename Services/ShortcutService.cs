using System.IO;
using System.Runtime.InteropServices;

namespace MediaStudio.Services;

public enum ShortcutLocation { Desktop, StartMenu }

/// <summary>The answer from the one-time "create shortcuts?" box: which places to put a MediaStudio shortcut.</summary>
public sealed record ShortcutChoice(bool Desktop, bool StartMenu);

/// <summary>
/// Makes a MediaStudio.lnk on the desktop and/or in the Start menu, pointing at the running exe. Nothing is created unless the user asks
/// (a button in Settings, or a ticked box in the first-run question). The update helper replaces the exe in place, so a shortcut keeps working after an update.
/// </summary>
public sealed class ShortcutService
{
    public const string FileName = "MediaStudio.lnk";
    private readonly string _desktop;
    private readonly string _startMenu;
    private readonly string? _target;

    /// <param name="targetPath">The exe the shortcut opens; the running one when null.</param>
    public ShortcutService(string? desktopDirectory = null, string? startMenuDirectory = null, string? targetPath = null)
    {
        _desktop = desktopDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        _startMenu = startMenuDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        _target = targetPath ?? Environment.ProcessPath;
    }

    /// <summary>False when MediaStudio is not running from its own exe (a development run through dotnet.exe has nothing worth pointing at).</summary>
    public bool CanCreate => !string.IsNullOrEmpty(_target) && File.Exists(_target)
        && string.Equals(Path.GetFileName(_target), "MediaStudio.exe", StringComparison.OrdinalIgnoreCase);

    public string PathFor(ShortcutLocation location) => Path.Combine(location == ShortcutLocation.Desktop ? _desktop : _startMenu, FileName);

    public bool Exists(ShortcutLocation location) => File.Exists(PathFor(location));

    /// <summary>Creates (or replaces) the shortcut and returns its path. Throws when the folder cannot be written.</summary>
    public string Create(ShortcutLocation location)
    {
        if (!CanCreate) throw new InvalidOperationException("ไม่พบไฟล์ MediaStudio.exe ที่กำลังใช้งาน");
        var path = PathFor(location);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteLink(path, _target!);
        return path;
    }

    /// <summary>Where an existing shortcut points, or null when it is missing or unreadable.</summary>
    public static string? ReadTarget(string linkPath)
    {
        if (!File.Exists(linkPath)) return null;
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            dynamic s = shell!;
            link = s.CreateShortcut(linkPath);
            return (string?)((dynamic)link).TargetPath;
        }
        catch { return null; }
        finally { Release(link); Release(shell); }
    }

    private static void WriteLink(string linkPath, string target)
    {
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host ไม่พร้อมใช้งาน"));
            dynamic s = shell!;
            link = s.CreateShortcut(linkPath);
            dynamic l = link!;
            l.TargetPath = target;
            l.WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty;
            l.Description = "MediaStudio";
            l.IconLocation = target + ",0";
            l.Save();
        }
        finally { Release(link); Release(shell); }
    }

    private static void Release(object? com) { if (com is not null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com); }
}
