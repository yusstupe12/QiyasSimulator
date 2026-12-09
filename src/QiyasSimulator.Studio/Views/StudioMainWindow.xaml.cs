using System.Windows;
using QiyasSimulator.Studio.ViewModels;

namespace QiyasSimulator.Studio.Views;

public partial class StudioMainWindow : Window
{
    private readonly StudioMainViewModel _viewModel;

    public StudioMainWindow(StudioMainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
    }
}
