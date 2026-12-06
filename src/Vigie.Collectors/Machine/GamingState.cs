using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Vigie.Collectors.Machine;

public sealed record GameInfo(string Name, string Launcher, string? InstallPath, string? Executable);

public sealed record GpuPreference(string Executable, int Preference)
{
    public string Label => Preference switch
    {
        1 => "Économie d'énergie (iGPU)",
        2 => "Hautes performances (GPU dédié)",
        _ => "Laisser Windows décider",
    };
}

public sealed record GamingSettings(bool? GameModeEnabled, bool? HagsEnabled, bool? BackgroundRecording, bool? CaptureEnabled, string? DirectXGlobal, IReadOnlyList<GpuPreference> GpuPreferences);

/// <summary>Windows gaming settings and installed games, read from launcher manifests (no injection, no process access).</summary>
public static partial class GamingState
{
    public const string GpuPreferencesKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    public const string GameBarKey = @"Software\Microsoft\GameBar";
    public const string GraphicsDriversKey = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";

    public static GamingSettings Settings()
    {
        using var gameBar = Registry.CurrentUser.OpenSubKey(GameBarKey);
        bool? gameMode = gameBar?.GetValue("AutoGameModeEnabled") is int gm ? gm == 1 : null;
        using var gd = Registry.LocalMachine.OpenSubKey(GraphicsDriversKey);
        bool? hags = gd?.GetValue("HwSchMode") is int hw ? hw == 2 : null;
        using var store = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore");
        bool? dvr = store?.GetValue("GameDVR_Enabled") is int d ? d == 1 : null;
        using var cap = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
        bool? capture = cap?.GetValue("AppCaptureEnabled") is int c ? c == 1 : null;
        using var prefs = Registry.CurrentUser.OpenSubKey(GpuPreferencesKey);
        var list = new List<GpuPreference>();
        string? global = null;
        if (prefs is not null)
        {
            foreach (var name in prefs.GetValueNames())
            {
                var value = prefs.GetValue(name) as string ?? string.Empty;
                if (name == "DirectXUserGlobalSettings")
                {
                    global = value;
                    continue;
                }

                var m = PrefRegex().Match(value);
                list.Add(new GpuPreference(name, m.Success ? int.Parse(m.Groups[1].Value) : 0));
            }
        }

        // Absent AutoGameModeEnabled means the Windows 11 default: on.
        return new GamingSettings(gameMode ?? true, hags, dvr, capture, global, list);
    }

    public static IReadOnlyList<GameInfo> InstalledGames()
    {
        var games = new List<GameInfo>();
        Steam(games);
        Epic(games);
        Gog(games);
        Xbox(games);
        return [.. games.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(g => g.Name)];
    }

    private static void Steam(List<GameInfo> sink)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is not string steam)
            {
                return;
            }

            var libraries = new List<string> { Path.Combine(steam.Replace('/', '\\'), "steamapps") };
            var vdf = Path.Combine(libraries[0], "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (Match m in VdfPath().Matches(File.ReadAllText(vdf)))
                {
                    libraries.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
                }
            }

            foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
            {
                foreach (var acf in Directory.EnumerateFiles(lib, "appmanifest_*.acf"))
                {
                    var text = File.ReadAllText(acf);
                    var name = VdfValue(text, "name");
                    var dir = VdfValue(text, "installdir");
                    if (name is null || name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase) || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    sink.Add(new GameInfo(name, "Steam", dir is null ? null : Path.Combine(lib, "common", dir), null));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable library: skip.
        }
    }

    private static void Epic(List<GameInfo> sink)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                var name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                var loc = r.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                var exe = r.TryGetProperty("LaunchExecutable", out var e) ? e.GetString() : null;
                if (name is not null)
                {
                    sink.Add(new GameInfo(name, "Epic Games", loc, loc is null || exe is null ? null : Path.Combine(loc, exe)));
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Corrupt manifest: skip.
            }
        }
    }

    private static void Gog(List<GameInfo> sink)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root is null)
        {
            return;
        }

        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            if (k?.GetValue("gameName") is string name)
            {
                sink.Add(new GameInfo(name, "GOG", k.GetValue("path") as string, k.GetValue("exe") as string));
            }
        }
    }

    private static void Xbox(List<GameInfo> sink)
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var dir = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                foreach (var game in Directory.EnumerateDirectories(dir).Where(d => !Path.GetFileName(d).StartsWith('.')))
                {
                    sink.Add(new GameInfo(Path.GetFileName(game), "Xbox / Microsoft Store", game, null));
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Protected folder: skip.
            }
        }
    }

    private static string? VdfValue(string text, string key)
    {
        var m = Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"GpuPreference=(\d)")]
    private static partial Regex PrefRegex();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();
}
