using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Vigie.Collectors.Bench;

/// <summary>One measured figure: mean of the runs and the half-width of its 95 % confidence interval.</summary>
public sealed record BenchResult(string Kind, string Label, double Value, string Unit, double? Margin, bool HigherIsBetter, int Runs, string Details);

public enum Verdict
{
    Better,
    WithinMargin,
    Worse,
}

public static class Stats
{
    private static readonly double[] T95 = [12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131];

    /// <summary>Mean and 95 % confidence half-width (Student's t). One value: no margin.</summary>
    public static (double Mean, double? Margin) MeanWithMargin(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return (double.NaN, null);
        }

        var mean = values.Average();
        if (values.Count < 2)
        {
            return (mean, null);
        }

        var sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
        var df = values.Count - 1;
        var t = df <= T95.Length ? T95[df - 1] : 1.96;
        return (mean, t * sd / Math.Sqrt(values.Count));
    }

    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return double.NaN;
        }

        var rank = p / 100 * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }

    /// <summary>
    /// A change counts only when it is larger than both measurements' margins together and than 3 % (run-to-run noise
    /// that the margin of a few runs can underestimate).
    /// </summary>
    public static Verdict Compare(double before, double? beforeMargin, double after, double? afterMargin, bool higherIsBetter)
    {
        var delta = after - before;
        var noise = Math.Max((beforeMargin ?? 0) + (afterMargin ?? 0), Math.Abs(before) * 0.03);
        if (Math.Abs(delta) <= noise)
        {
            return Verdict.WithinMargin;
        }

        return (delta > 0) == higherIsBetter ? Verdict.Better : Verdict.Worse;
    }
}

/// <summary>Processor: SHA-256 over an in-memory buffer, the same work on every machine. Score in MB/s hashed.</summary>
public static class CpuBench
{
    public static BenchResult Run(bool allCores, int runs = 3, double secondsPerRun = 3, CancellationToken ct = default)
    {
        var threads = allCores ? Environment.ProcessorCount : 1;
        var scores = new List<double>();
        for (var r = 0; r < runs; r++)
        {
            ct.ThrowIfCancellationRequested();
            long total = 0;
            var until = Stopwatch.GetTimestamp() + (long)(secondsPerRun * Stopwatch.Frequency);
            var sw = Stopwatch.StartNew();
            Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, _ =>
            {
                var buffer = new byte[64 * 1024];
                Random.Shared.NextBytes(buffer);
                Span<byte> hash = stackalloc byte[32];
                long local = 0;
                while (Stopwatch.GetTimestamp() < until)
                {
                    SHA256.HashData(buffer, hash);
                    local += buffer.Length;
                }

                Interlocked.Add(ref total, local);
            });
            scores.Add(total / sw.Elapsed.TotalSeconds / 1e6);
        }

        var (mean, margin) = Stats.MeanWithMargin(scores);
        return new BenchResult("cpu", allCores ? $"Processeur, {threads} threads" : "Processeur, 1 thread", mean, "Mo/s", margin, true, runs,
            "Hachage SHA-256 d'un tampon en mémoire : " + string.Join(" ; ", scores.Select(s => s.ToString("0", CultureInfo.InvariantCulture))));
    }
}

/// <summary>Memory: copy of a 256 MiB buffer split across all cores. Score in Go/s copied.</summary>
public static class MemoryBench
{
    public static BenchResult Run(int runs = 3, CancellationToken ct = default)
    {
        const int size = 256 * 1024 * 1024;
        var source = new byte[size];
        var target = new byte[size];
        Random.Shared.NextBytes(source.AsSpan(0, 1024 * 1024));
        source.AsSpan().CopyTo(target); // Pages touched once before timing.
        var threads = Math.Min(Environment.ProcessorCount, 16);
        var chunk = size / threads;
        var scores = new List<double>();
        for (var r = 0; r < runs; r++)
        {
            ct.ThrowIfCancellationRequested();
            const int passes = 8;
            var sw = Stopwatch.StartNew();
            Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, i =>
            {
                for (var p = 0; p < passes; p++)
                {
                    source.AsSpan(i * chunk, chunk).CopyTo(target.AsSpan(i * chunk, chunk));
                }
            });
            scores.Add((double)size * passes / sw.Elapsed.TotalSeconds / 1e9);
        }

        var (mean, margin) = Stats.MeanWithMargin(scores);
        return new BenchResult("memory", "Mémoire, copie", mean, "Go/s", margin, true, runs,
            $"Copie de 256 Mio sur {threads} threads, 8 passes : " + string.Join(" ; ", scores.Select(s => s.ToString("0.0", CultureInfo.InvariantCulture))));
    }
}

public sealed record DiskRun(double MegabytesPerSecond, double Iops, double AverageLatencyMs, double? P99LatencyMs);

/// <summary>
/// Storage: Microsoft DiskSpd on a 1 GiB test file, reads only (no wear beyond creating the file once), cache disabled.
/// Fixed arguments: the user only chooses the drive.
/// </summary>
public static class DiskBench
{
    private static readonly (string Label, string Args, bool Sequential)[] Tests =
    [
        ("Lecture séquentielle 1 Mio Q8T1", "-b1M -o8 -t1 -si", true),
        ("Lecture aléatoire 4 Kio Q32T4", "-b4K -o32 -t4 -r", false),
        ("Lecture aléatoire 4 Kio Q1T1", "-b4K -o1 -t1 -r", false),
    ];

    /// <summary>
    /// Microsoft's DiskSpd binaries are not redistributable: Vigie downloads the official release into this folder,
    /// with the user's consent and a pinned SHA-256 (see the app's DiskSpdDownloader).
    /// </summary>
    public static string? DownloadFolder { get; set; }

    public static string? ToolPath(string? baseDirectory = null) => FindTool(baseDirectory ?? AppContext.BaseDirectory, Path.Combine("diskspd", "amd64", "diskspd.exe"), "diskspd.exe");

    internal static string? FindTool(string start, params string[] names)
    {
        var folders = new[] { Path.Combine(start, "tools") }
            .Concat(DownloadFolder is null ? [] : [DownloadFolder])
            .Concat(Ancestors(start).Select(a => Path.Combine(a, "third_party")));
        foreach (var dir in folders)
        {
            foreach (var n in names)
            {
                var p = Path.Combine(dir, n);
                if (File.Exists(p))
                {
                    return p;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> Ancestors(string dir)
    {
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            yield return d.FullName;
        }
    }

    public static string TestFolder(char drive, string userDataFolder) =>
        char.ToUpperInvariant(drive) == char.ToUpperInvariant(Path.GetPathRoot(userDataFolder)![0]) ? Path.Combine(userDataFolder, "bench") : $@"{char.ToUpperInvariant(drive)}:\VigieBench";

    public static async Task<IReadOnlyList<BenchResult>> RunAsync(char drive, string userDataFolder, int runs = 3, int seconds = 5, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var tool = ToolPath() ?? throw new FileNotFoundException("DiskSpd est introuvable dans le dossier d'installation de Vigie.");
        if (!char.IsAsciiLetter(drive))
        {
            throw new ArgumentException("Lecteur invalide.", nameof(drive));
        }

        var info = new DriveInfo(drive.ToString());
        if (!info.IsReady || info.DriveType != DriveType.Fixed)
        {
            throw new InvalidOperationException("Seuls les lecteurs fixes prêts sont mesurés.");
        }

        if (info.AvailableFreeSpace < 3L * 1024 * 1024 * 1024)
        {
            throw new InvalidOperationException("Il faut au moins 3 Go libres sur le lecteur pour le fichier de test de 1 Go.");
        }

        var folder = TestFolder(drive, userDataFolder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "vigie-bench.dat");
        var results = new List<BenchResult>();
        try
        {
            foreach (var (label, args, sequential) in Tests)
            {
                var samples = new List<DiskRun>();
                for (var r = 0; r < runs; r++)
                {
                    progress?.Report($"{label} : passe {r + 1}/{runs}");
                    var xml = await RunToolAsync(tool, $"-c1G -d{seconds} -W1 {args} -Sh -L -w0 -Rxml \"{file}\"", TimeSpan.FromSeconds(seconds + 120), ct).ConfigureAwait(false);
                    samples.Add(Parse(xml));
                }

                var values = samples.Select(s => sequential ? s.MegabytesPerSecond : s.Iops).ToList();
                var (mean, margin) = Stats.MeanWithMargin(values);
                var lat = samples.Average(s => s.AverageLatencyMs);
                var p99 = samples.Where(s => s.P99LatencyMs is not null).Select(s => s.P99LatencyMs!.Value).DefaultIfEmpty(double.NaN).Average();
                results.Add(new BenchResult("disk", $"{drive}: {label}", mean, sequential ? "Mo/s" : "IOPS", margin, true, runs,
                    $"Latence moyenne {lat.ToString("0.000", CultureInfo.InvariantCulture)} ms" + (double.IsNaN(p99) ? string.Empty : $", 99e centile {p99.ToString("0.000", CultureInfo.InvariantCulture)} ms")
                    + " · DiskSpd, cache désactivé, lectures seules"));
            }
        }
        finally
        {
            try
            {
                File.Delete(file);
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (IOException)
            {
                // Left behind only if locked; the next run reuses it.
            }
        }

        return results;
    }

    private static async Task<string> RunToolAsync(string tool, string arguments, TimeSpan timeout, CancellationToken ct)
    {
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo(tool, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true },
        };
        p.Start();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var output = p.StandardOutput.ReadToEndAsync(limit.Token);
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            p.Kill(true);
            throw;
        }

        var text = await output.ConfigureAwait(false);
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException("DiskSpd a échoué : " + text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim());
        }

        return text;
    }

    /// <summary>Reads DiskSpd's XML report; a warning line may precede it.</summary>
    internal static DiskRun Parse(string output)
    {
        var start = output.IndexOf("<Results", StringComparison.Ordinal);
        if (start < 0)
        {
            throw new FormatException("Rapport DiskSpd illisible.");
        }

        var span = XDocument.Parse(output[start..]).Root!.Element("TimeSpan") ?? throw new FormatException("Rapport DiskSpd sans mesure.");
        var seconds = D(span.Element("TestTimeSeconds"));
        var targets = span.Elements("Thread").SelectMany(t => t.Elements("Target")).ToList();
        var bytes = targets.Sum(t => D(t.Element("ReadBytes")));
        var count = targets.Sum(t => D(t.Element("ReadCount")));
        var latency = span.Element("Latency");
        double? p99 = latency?.Elements("Bucket").FirstOrDefault(b => D(b.Element("Percentile")) is >= 98.99 and <= 99.01)?.Element("ReadMilliseconds") is { } e ? D(e) : null;
        return new DiskRun(bytes / seconds / 1e6, count / seconds, D(latency?.Element("AverageReadMilliseconds")), p99);
    }

    private static double D(XElement? e) => e is null ? 0 : double.Parse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
}

public sealed record FrameStats(string Process, int Frames, double Seconds, double AverageFps, double? MarginFps, double OnePercentLowFps, double AverageFrameTimeMs, double P99FrameTimeMs);

/// <summary>
/// Frame rate of a running game, measured by Intel PresentMon from Windows' own presentation events (ETW).
/// Nothing is injected into the game. ETW tracing needs administrator rights: Windows asks once per measurement.
/// </summary>
public static partial class FrameCapture
{
    public static string? ToolPath(string? baseDirectory = null) => DiskBench.FindTool(baseDirectory ?? AppContext.BaseDirectory, "PresentMon.exe");

    public static bool IsValidProcessName(string name) => ProcessName().IsMatch(name);

    public static async Task<FrameStats> CaptureAsync(string processName, int seconds, string outputFolder, CancellationToken ct = default)
    {
        var tool = ToolPath() ?? throw new FileNotFoundException("PresentMon est introuvable dans le dossier d'installation de Vigie.");
        if (!IsValidProcessName(processName))
        {
            throw new ArgumentException("Nom de processus invalide.", nameof(processName));
        }

        if (seconds is < 5 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "Durée entre 5 et 300 secondes.");
        }

        Directory.CreateDirectory(outputFolder);
        var csv = Path.Combine(outputFolder, $"frames-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var args = $"--process_name \"{processName}\" --timed {seconds} --terminate_after_timed --output_file \"{csv}\" --no_console_stats --stop_existing_session --v2_metrics --session_name VigiePresentMon";
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo(tool, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Autorisation administrateur refusée : aucune mesure.");
        }

        if (p is null)
        {
            throw new InvalidOperationException("PresentMon n'a pas démarré.");
        }

        using (p)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds + 60));
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }

        if (!File.Exists(csv))
        {
            throw new InvalidOperationException($"Aucune image enregistrée : « {processName} » n'a rien affiché pendant la mesure (jeu en pause, minimisé ou fermé ?).");
        }

        try
        {
            return Parse(await File.ReadAllTextAsync(csv, ct).ConfigureAwait(false), processName);
        }
        finally
        {
            File.Delete(csv);
        }
    }

    /// <summary>PresentMon CSV (2.x "FrameTime" or 1.x "MsBetweenPresents" column), rows of the target process only.</summary>
    internal static FrameStats Parse(string csv, string processName)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2)
        {
            throw new FormatException("Aucune image enregistrée.");
        }

        var header = lines[0].Split(',');
        var app = Array.IndexOf(header, "Application");
        var ft = Array.IndexOf(header, "FrameTime");
        if (ft < 0)
        {
            ft = Array.IndexOf(header, "MsBetweenPresents");
        }

        if (ft < 0)
        {
            throw new FormatException("Colonne de temps d'image absente du fichier PresentMon.");
        }

        var times = new List<double>();
        foreach (var line in lines.Skip(1))
        {
            var cells = line.Split(',');
            if (cells.Length <= ft || (app >= 0 && !string.Equals(cells[app], processName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (double.TryParse(cells[ft], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < 5000)
            {
                times.Add(ms);
            }
        }

        if (times.Count < 10)
        {
            throw new FormatException("Trop peu d'images enregistrées pour une mesure fiable.");
        }

        // Margin on the average frame rate: 10 consecutive blocks, so correlated frames do not shrink the interval artificially.
        var blocks = Enumerable.Range(0, 10).Select(i => times.Skip(i * times.Count / 10).Take(times.Count / 10).ToList()).Where(b => b.Count > 0)
            .Select(b => 1000.0 / b.Average()).ToList();
        var (_, margin) = Stats.MeanWithMargin(blocks);
        var sorted = times.Order().ToList();
        var avg = times.Average();
        var p99 = Stats.Percentile(sorted, 99);

        // "1 % low": frame rate over the slowest 1 % of frames, as CapFrameX and most reviews report it.
        var slowest = sorted.Skip(sorted.Count - Math.Max(1, (int)Math.Ceiling(sorted.Count * 0.01))).Average();
        return new FrameStats(processName, times.Count, times.Sum() / 1000, 1000 / avg, margin, 1000 / slowest, avg, p99);
    }

    [GeneratedRegex(@"^[\w .\-()]{1,100}\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessName();
}
