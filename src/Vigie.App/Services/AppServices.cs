using System.IO;
using System.Text.Json;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.App.Services;

public sealed class AppPaths
{
    public string Data { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigie");

    public string Logs => Path.Combine(Data, "logs");

    public string UserJournal => Path.Combine(Data, "journal.jsonl");

    public string MachineJournal { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vigie", "journal-machine.jsonl");

    public string Database => Path.Combine(Data, "vigie.db");

    public string Settings => Path.Combine(Data, "settings.json");

    public string ServiceTools => Path.Combine(AppContext.BaseDirectory, "tools");
}

public sealed class AppSettings
{
    public string Language { get; set; } = "fr-FR";

    public bool SimulationByDefault { get; set; }

    public bool ShowSensitive { get; set; }

    public bool AnalyzeOnStart { get; set; } = true;

    public bool CheckForUpdates { get; set; } = true;

    public int RefreshMs { get; set; } = 1000;

    /// <summary>Closing the window leaves Vigie in the notification area, where it keeps watching.</summary>
    public bool KeepInTray { get; set; } = true;

    /// <summary>The first close to the notification area is explained once.</summary>
    public bool TrayHintShown { get; set; }

    public bool AlertsEnabled { get; set; } = true;

    public int AlertCpuTempC { get; set; } = 90;

    public int AlertGpuTempC { get; set; } = 85;

    public int AlertMemoryPercent { get; set; } = 95;

    public int AlertDiskFreePercent { get; set; } = 10;

    /// <summary>Once a week, when the PC is quiet, Vigie analyses it and says what it found (it changes nothing).</summary>
    public bool WeeklyAnalysis { get; set; } = true;

    public DateTimeOffset? LastWeeklyAnalysis { get; set; }

    /// <summary>Suggestions the user chose to hide (recommendation ids); they can be shown again.</summary>
    public List<string> DismissedRecommendations { get; set; } = [];

    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings() : new AppSettings();
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Composition root: one instance of each service for the whole app.</summary>
public sealed class AppServices : IDisposable
{
    private AppServices()
    {
        Directory.CreateDirectory(Paths.Data);
        Settings = AppSettings.Load(Paths.Settings);
        UserJournal = new JsonlJournal(Paths.UserJournal);
        History = new HistoryStore(Paths.Database);
        Elevated = new ElevatedRunner();
        Actions = new ActionService(System, Catalog, UserJournal, Elevated);
        Analysis = new AnalysisService(System, Catalog, UserJournal, Elevated, History);
        // A change made from any page re-runs the analysis: applied advice disappears everywhere.
        Actions.SystemChanged += Analysis.RefreshSoon;
        Monitor = new LiveMonitor(Settings.RefreshMs, ServiceClient);
    }

    public static AppServices Current { get; } = new();

    public AppPaths Paths { get; } = new();

    public AppSettings Settings { get; }

    public RealSystemContext System { get; } = new();

    public OperationCatalog Catalog { get; } = Vigie.Operations.Ops.Catalog.Create();

    public JsonlJournal UserJournal { get; }

    public HistoryStore History { get; }

    public ElevatedRunner Elevated { get; }

    public ActionService Actions { get; }

    public AnalysisService Analysis { get; }

    public ServiceClient ServiceClient { get; } = new();

    public LiveMonitor Monitor { get; }

    public void SaveSettings() => Settings.Save(Paths.Settings);

    public void Dispose()
    {
        Monitor.Dispose();
        ServiceClient.Dispose();
        History.Dispose();
    }
}
