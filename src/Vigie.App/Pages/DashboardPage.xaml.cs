using System.Windows.Controls;
using Vigie.App.ViewModels;

namespace Vigie.App.Pages;

public partial class DashboardPage : Page
{
    public DashboardPage()
    {
        InitializeComponent();
        DataContext = ViewModel = new DashboardViewModel();
    }

    public DashboardViewModel ViewModel { get; }
}
