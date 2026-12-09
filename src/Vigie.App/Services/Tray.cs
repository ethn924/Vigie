using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Forms = System.Windows.Forms;

namespace Vigie.App.Services;

/// <summary>Vigie's icon in the notification area: open, quit, and Windows notifications for alerts.</summary>
public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private AlertTarget? _clickTarget;

    public TrayService(Action<AlertTarget?> open, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Ouvrir Vigie", null, (_, _) => open(null));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quitter Vigie", null, (_, _) => exit());
        _icon = new Forms.NotifyIcon
        {
            Text = "Vigie",
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                open(null);
            }
        };
        _icon.BalloonTipClicked += (_, _) => open(_clickTarget);
    }

    public void Notify(string title, string text, AlertTarget? target, bool warning = true)
    {
        _clickTarget = target;
        _icon.ShowBalloonTip(10_000, Cut(title, 63), Cut(text, 255), warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    /// <summary>The text shown when the mouse rests on the icon.</summary>
    public void SetStatus(string text) => _icon.Text = Cut(text, 127);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static System.Drawing.Icon LoadIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/vigie.ico"));
        if (resource is null)
        {
            return System.Drawing.SystemIcons.Application;
        }

        using var stream = resource.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}

/// <summary>
/// Watches in the background, every 30 seconds, while Vigie runs (window open or in the notification area):
/// temperatures, memory, free space, disk health. Thresholds come from the settings.
/// </summary>
public sealed class AlertService : IDisposable
{
    private static readonly TimeSpan DiskHealthEvery = TimeSpan.FromMinutes(10);

    private readonly AppServices _app;
    private readonly TrayService _tray;
    private readonly AlertEvaluator _evaluator = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private IReadOnlyList<DiskHealth>? _disks;
    private DateTimeOffset _disksAt = DateTimeOffset.MinValue;
    private bool _busy;

    public AlertService(AppServices app, TrayService tray)
    {
        _app = app;
        _tray = tray;
        _timer.Tick += async (_, _) => await TickAsync();
    }

    /// <summary>Latest alerts first, kept for this session (shown in Settings).</summary>
    public ObservableCollection<Alert> Recent { get; } = [];

    public void Start()
    {
        _timer.Start();
        _ = TickAsync();
    }

    public AlertThresholds Thresholds => new(_app.Settings.AlertCpuTempC, _app.Settings.AlertGpuTempC, _app.Settings.AlertMemoryPercent, _app.Settings.AlertDiskFreePercent);

    private async Task TickAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var live = _app.Monitor.Latest;
            _tray.SetStatus(Status(live));
            if (!_app.Settings.AlertsEnabled)
            {
                return;
            }

            var now = DateTimeOffset.Now;
            if (now - _disksAt > DiskHealthEvery && _app.ServiceClient.Connected)
            {
                _disksAt = now;
                try
                {
                    _disks = (await _app.ServiceClient.AskAsync<ServiceDisks>(ServiceProtocol.Disks))?.Disks;
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    // Disk health is checked again at the next round.
                }
            }

            await WeeklyAsync(now, live);
            foreach (var alert in _evaluator.Evaluate(now, live, Drives(), _disks, Thresholds))
            {
                _tray.Notify(alert.Title, alert.Text, alert.Target);
                Recent.Insert(0, alert);
                while (Recent.Count > 20)
                {
                    Recent.RemoveAt(Recent.Count - 1);
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("Alertes", ex);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Weekly check-up: seven days after the last one, when the processor is quiet, a full analysis runs in the
    /// background and its result is announced (nothing is changed). Nothing to report, nothing shown.
    /// </summary>
    private async Task WeeklyAsync(DateTimeOffset now, MonitorSnapshot? live)
    {
        var s = _app.Settings;
        if (!s.WeeklyAnalysis)
        {
            return;
        }

        if (s.LastWeeklyAnalysis is null)
        {
            s.LastWeeklyAnalysis = now;
            _app.SaveSettings();
            return;
        }

        if (now - s.LastWeeklyAnalysis < TimeSpan.FromDays(7) || _app.Analysis.IsRunning || live?.Value("cpu.load") is >= 30)
        {
            return;
        }

        s.LastWeeklyAnalysis = now;
        _app.SaveSettings();
        var result = await _app.Analysis.AnalyzeAsync();
        var hidden = s.DismissedRecommendations.ToHashSet(StringComparer.Ordinal);
        var safe = result.Recommendations.Count(r => r.Class == RecommendationClass.Safe && r.Actionable && !hidden.Contains(r.Id));
        var review = result.Recommendations.Count(r => r.Class is RecommendationClass.Moderate or RecommendationClass.Advanced && !hidden.Contains(r.Id));
        // Applications with a newer version in the winget catalog (drivers aside: Vigie never updates them).
        var updates = 0;
        if (_app.System.Packages.IsAvailable)
        {
            try
            {
                updates = (await _app.System.Packages.UpdatesAsync(CancellationToken.None)).Count(u => !Vigie.Operations.Ops.AppInstallOperation.IsDriverPackage(u.Id, u.Name));
            }
            catch (InvalidOperationException ex)
            {
                App.Log("Bilan : mises à jour", ex);
            }
        }

        var apps = updates > 0 ? $" {updates} application(s) ont aussi une mise à jour." : string.Empty;
        if (safe + review > 0)
        {
            _tray.Notify("Bilan de la semaine", $"{safe} correction(s) sûre(s) prête(s), {review} suggestion(s) à examiner.{apps} Cliquez pour ouvrir Optimiser : rien n'est changé sans votre accord.", AlertTarget.Optimize, warning: false);
        }
        else if (updates > 0)
        {
            _tray.Notify("Bilan de la semaine", $"{updates} application(s) ont une version plus récente. Cliquez pour les voir : rien n'est installé sans votre accord.", AlertTarget.Updates, warning: false);
        }
    }

    private static List<DriveSpace> Drives()
    {
        var list = new List<DriveSpace>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType == DriveType.Fixed && d.IsReady)
                {
                    list.Add(new DriveSpace(d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize));
                }
            }
            catch (IOException)
            {
                // A drive that went away between listing and reading.
            }
        }

        return list;
    }

    private static string Status(MonitorSnapshot? s)
    {
        if (s is null)
        {
            return "Vigie";
        }

        var parts = new List<string> { "Vigie" };
        if (s.Value("cpu.load") is { } cpu)
        {
            parts.Add($"processeur {cpu:0} %");
        }

        if (s.Value("cpu.temp") is { } t)
        {
            parts.Add($"{t:0} °C");
        }

        if (s.Value("mem.load") is { } m)
        {
            parts.Add($"mémoire {m:0} %");
        }

        return string.Join(" · ", parts);
    }

    public void Dispose() => _timer.Stop();
}
