using System.Windows;
using Vigie.Collectors.Live;
using Vigie.Core.Model;

namespace Vigie.App.Services;

/// <summary>
/// Samples every live source on a background thread and keeps a short history per sensor for the charts.
/// Readings from the Vigie service (temperatures, fans, SMART) are merged in when it is running.
/// </summary>
public sealed class LiveMonitor : IDisposable
{
    public const int HistoryLength = 120;

    private readonly List<ILiveSource> _sources = [];
    private readonly Dictionary<string, Queue<double>> _history = [];
    private readonly ServiceClient _service;
    private readonly CancellationTokenSource _stop = new();
    private readonly int _intervalMs;
    private Task? _loop;

    public LiveMonitor(int intervalMs, ServiceClient service)
    {
        _intervalMs = Math.Clamp(intervalMs, 500, 5000);
        _service = service;
    }

    public event Action<MonitorSnapshot>? Updated;

    public MonitorSnapshot? Latest { get; private set; }

    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _loop = Task.Run(async () =>
        {
            // Sources are created on the sampling thread: some counters are slow to open.
            foreach (var factory in new Func<ILiveSource>[] { () => new CpuCounterSource(), () => new MemorySource(), () => new DiskSource(), () => new NetworkSource(), () => new NvidiaSource() })
            {
                try
                {
                    _sources.Add(factory());
                }
                catch (Exception)
                {
                    // A source that cannot start is simply absent; the coverage view says why.
                }
            }

            while (!_stop.IsCancellationRequested)
            {
                var now = DateTimeOffset.Now;
                var readings = new List<SensorReading>();
                var unavailable = new List<string>();
                foreach (var s in _sources)
                {
                    if (!s.IsAvailable)
                    {
                        unavailable.Add($"{s.Name} : {s.UnavailableReason}");
                        continue;
                    }

                    readings.AddRange(s.Read(now));
                }

                if (_service.Latest is { } fromService && now - fromService.At < TimeSpan.FromSeconds(5))
                {
                    readings.AddRange(fromService.Readings.Where(r => readings.All(x => x.Id != r.Id)));
                }
                else
                {
                    unavailable.Add("Service Vigie : non connecté (températures processeur, ventilateurs et SMART indisponibles)");
                }

                var snapshot = new MonitorSnapshot(now, readings, unavailable);
                lock (_history)
                {
                    foreach (var r in readings.Where(r => r.Value is not null))
                    {
                        if (!_history.TryGetValue(r.Id, out var q))
                        {
                            _history[r.Id] = q = new Queue<double>(HistoryLength + 1);
                        }

                        q.Enqueue(r.Value!.Value);
                        while (q.Count > HistoryLength)
                        {
                            q.Dequeue();
                        }
                    }
                }

                Latest = snapshot;
                Application.Current?.Dispatcher.BeginInvoke(() => Updated?.Invoke(snapshot));
                try
                {
                    await Task.Delay(_intervalMs, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    public double[] History(string id)
    {
        lock (_history)
        {
            return _history.TryGetValue(id, out var q) ? [.. q] : [];
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(2000);
        }
        catch (AggregateException)
        {
        }

        foreach (var s in _sources)
        {
            s.Dispose();
        }

        _stop.Dispose();
    }
}
