using System.Security;
using Microsoft.Win32;

namespace Vigie.Collectors.Machine;

/// <summary>How long Windows has run since its last real start, and whether it waits for a restart to finish an update.</summary>
public static class SystemState
{
    public const string UptimeSource = "GetTickCount64 : temps depuis le dernier vrai démarrage (le démarrage rapide ne le remet pas à zéro)";

    public const string RebootSource = @"Registre : Component Based Servicing\RebootPending et WindowsUpdate\Auto Update\RebootRequired";

    private static readonly string[] RebootKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
    ];

    public static TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>True when Windows Update or a component install waits for a restart; null when the keys cannot be read.</summary>
    public static bool? RebootPending()
    {
        try
        {
            foreach (var path in RebootKeys)
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                if (key is not null)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>« 3 j 4 h », « 5 h 12 min », « 12 min ».</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} j {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Max(1, (int)t.TotalMinutes)} min";
}
