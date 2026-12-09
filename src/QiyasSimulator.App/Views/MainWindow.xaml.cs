using System.Windows;
using System.Windows.Input;
using QiyasSimulator.App.ViewModels;

namespace QiyasSimulator.App.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private WindowState _previousWindowState = WindowState.Normal;
    private WindowStyle _previousWindowStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _previousResizeMode = ResizeMode.CanResize;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
        _viewModel.ExamPresentationModeChanged += OnExamPresentationModeChanged;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
    }

    private void OnExamPresentationModeChanged(object? sender, bool enteringExam)
    {
        if (enteringExam)
        {
            _previousWindowState = WindowState;
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;

            // Smooth single-window maximized exam presentation (NEVER Topmost=True!)
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;
            WindowState = _previousWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsExamVisible || _viewModel.ActiveExamViewModel is null)
            return;

        // Ctrl+Shift+Q confirms early exit back to launcher cleanly
        if (e.Key == Key.Q && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            _viewModel.ActiveExamViewModel.RequestEarlyExitConfirmation();
        }
    }
}
