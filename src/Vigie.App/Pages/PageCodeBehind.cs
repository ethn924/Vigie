using System.Windows.Controls;
using Vigie.App.ViewModels;

namespace Vigie.App.Pages;

public partial class HardwarePage : Page
{
    public HardwarePage()
    {
        InitializeComponent();
        DataContext = new HardwareViewModel();
    }
}

public partial class CoveragePage : Page
{
    public CoveragePage()
    {
        InitializeComponent();
        DataContext = new CoverageViewModel();
    }
}

public partial class DiagnosticsPage : Page
{
    public DiagnosticsPage()
    {
        InitializeComponent();
        DataContext = new DiagnosticsViewModel();
    }
}

public partial class StartupPage : Page
{
    public StartupPage()
    {
        InitializeComponent();
        DataContext = new StartupViewModel();
    }
}

public partial class GamingPage : Page
{
    public GamingPage()
    {
        InitializeComponent();
        DataContext = new GamingViewModel();
    }
}

public partial class NetworkPage : Page
{
    public NetworkPage()
    {
        InitializeComponent();
        DataContext = new NetworkViewModel();
    }
}

public partial class MaintenancePage : Page
{
    public MaintenancePage()
    {
        InitializeComponent();
        DataContext = new MaintenanceViewModel();
    }
}

public partial class SecurityPage : Page
{
    public SecurityPage()
    {
        InitializeComponent();
        DataContext = new SecurityViewModel();
    }
}

public partial class BenchmarksPage : Page
{
    public BenchmarksPage()
    {
        InitializeComponent();
        DataContext = new BenchmarksViewModel();
    }
}

public partial class HistoryPage : Page
{
    public HistoryPage()
    {
        InitializeComponent();
        DataContext = new HistoryViewModel();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                ((HistoryViewModel)DataContext).Reload();
            }
        };
    }
}

public partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        DataContext = new SettingsViewModel();
    }
}

public partial class ProcessesPage : Page
{
    public ProcessesPage()
    {
        InitializeComponent();
        var vm = new ProcessesViewModel();
        DataContext = vm;
        // Sampled only while the page is on screen: a monitoring tool must stay light in the background.
        Loaded += (_, _) => vm.OnShown();
        Unloaded += (_, _) => vm.OnHidden();
    }
}

public partial class StoragePage : Page
{
    public StoragePage()
    {
        InitializeComponent();
        DataContext = new StorageViewModel();
    }
}

public partial class NewPcPage : Page
{
    public NewPcPage()
    {
        InitializeComponent();
        DataContext = new NewPcViewModel();
    }
}

public partial class UpdatesPage : Page
{
    public UpdatesPage()
    {
        InitializeComponent();
        DataContext = new UpdatesViewModel();
    }
}
