using System.Diagnostics;

namespace Vigie.Collectors.Machine;

public sealed record ProcessInfo(int Pid, string Name, double CpuPercent, long WorkingSet, long PrivateBytes, string? Path, string? Company, bool Critical, int Threads, string? Description);

/// <summary>Process list with CPU usage computed between two samples. Never kills anything.</summary>
public sealed class ProcessMonitor
{
    public static readonly IReadOnlySet<string> CriticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "fontdrvhost",
        "Memory Compression", "LsaIso", "explorer", "sihost", "ctfmon", "MsMpEng", "SecurityHealthService", "audiodg", "spoolsv", "WUDFHost",
    };

    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _previous = [];
    private readonly Dictionary<int, (string? Path, string? Company, string? Description)> _meta = [];

    public IReadOnlyList<ProcessInfo> Sample()
    {
        var now = DateTime.UtcNow;
        var list = new List<ProcessInfo>();
        var seen = new HashSet<int>();
        var cores = Environment.ProcessorCount;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    var pid = p.Id;
                    seen.Add(pid);
                    TimeSpan cpu;
                    try
                    {
                        cpu = p.TotalProcessorTime;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        cpu = TimeSpan.Zero;
                    }

                    var percent = 0.0;
                    if (_previous.TryGetValue(pid, out var prev) && cpu > TimeSpan.Zero)
                    {
                        var wall = (now - prev.At).TotalMilliseconds;
                        if (wall > 0)
                        {
                            percent = Math.Max(0, (cpu - prev.Cpu).TotalMilliseconds / wall / cores * 100.0);
                        }
                    }

                    _previous[pid] = (cpu, now);
                    if (!_meta.TryGetValue(pid, out var meta))
                    {
                        meta = Meta(p);
                        _meta[pid] = meta;
                    }

                    list.Add(new ProcessInfo(pid, p.ProcessName, Math.Round(percent, 1), p.WorkingSet64, p.PrivateMemorySize64, meta.Path, meta.Company,
                        CriticalNames.Contains(p.ProcessName), p.Threads.Count, meta.Description));
                }
                catch (InvalidOperationException)
                {
                    // Process exited during enumeration.
                }
            }
        }

        foreach (var gone in _previous.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _previous.Remove(gone);
            _meta.Remove(gone);
        }

        return list;
    }

    private static (string? Path, string? Company, string? Description) Meta(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            if (path is null)
            {
                return (null, null, null);
            }

            var v = FileVersionInfo.GetVersionInfo(path);
            return (path, v.CompanyName?.Trim(), v.FileDescription?.Trim());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or FileNotFoundException)
        {
            return (null, null, null);
        }
    }
}
