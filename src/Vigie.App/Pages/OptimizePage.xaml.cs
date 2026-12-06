using System.Windows.Controls;
using Vigie.App.ViewModels;

namespace Vigie.App.Pages;

public partial class OptimizePage : Page
{
    public OptimizePage()
    {
        InitializeComponent();
        DataContext = ViewModel = new OptimizeViewModel();
        Instance = this;
    }

    public static OptimizePage? Instance { get; private set; }

    public OptimizeViewModel ViewModel { get; }
}
