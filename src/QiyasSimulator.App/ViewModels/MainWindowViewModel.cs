using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.App.ViewModels;

public enum ActiveScreen
{
    Launcher = 0,
    PdfImport = 1,
    Results = 2,
    Exam = 3
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IServiceProvider _serviceProvider;
    private IServiceScope? _activeExamScope;

    public MainWindowViewModel(
        ExamLauncherViewModel launcher,
        ImporterViewModel importer,
        AnalyticsViewModel analytics,
        IServiceProvider serviceProvider)
    {
        Launcher = launcher;
        Importer = importer;
        Analytics = analytics;
        _serviceProvider = serviceProvider;

        Launcher.StartExamRequested += OnStartExamRequested;
        CurrentScreen = ActiveScreen.Launcher;
    }

    public ExamLauncherViewModel Launcher { get; }
    public ImporterViewModel Importer { get; }
    public AnalyticsViewModel Analytics { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLauncherVisible))]
    [NotifyPropertyChangedFor(nameof(IsImporterVisible))]
    [NotifyPropertyChangedFor(nameof(IsResultsVisible))]
    [NotifyPropertyChangedFor(nameof(IsExamVisible))]
    private ActiveScreen _currentScreen = ActiveScreen.Launcher;

    [ObservableProperty] private ExamKioskViewModel? _activeExamViewModel;

    public bool IsLauncherVisible => CurrentScreen == ActiveScreen.Launcher;
    public bool IsImporterVisible => CurrentScreen == ActiveScreen.PdfImport;
    public bool IsResultsVisible => CurrentScreen == ActiveScreen.Results;
    public bool IsExamVisible => CurrentScreen == ActiveScreen.Exam;

    public event EventHandler<bool>? ExamPresentationModeChanged;

    public async Task InitializeAsync()
    {
        await Launcher.LoadAsync();
    }

    [RelayCommand]
    private async Task NavigateToLauncherAsync()
    {
        CurrentScreen = ActiveScreen.Launcher;
        ExamPresentationModeChanged?.Invoke(this, false);
        await Launcher.LoadAsync();
    }

    [RelayCommand]
    private void NavigateToImporter()
    {
        CurrentScreen = ActiveScreen.PdfImport;
        ExamPresentationModeChanged?.Invoke(this, false);
    }

    [RelayCommand]
    private async Task NavigateToResultsAsync()
    {
        CurrentScreen = ActiveScreen.Results;
        ExamPresentationModeChanged?.Invoke(this, false);
        await Analytics.LoadSessionsAsync();
    }

    private async void OnStartExamRequested(object? sender, ExamStartOptions options)
    {
        try
        {
            CleanupExamScope();
            _activeExamScope = _serviceProvider.CreateScope();
            var examVm = _activeExamScope.ServiceProvider.GetRequiredService<ExamKioskViewModel>();
            examVm.RequestExitExamView += OnExamCompletedOrExited;

            ActiveExamViewModel = examVm;
            await examVm.InitializeAndStartAsync(options);

            CurrentScreen = ActiveScreen.Exam;
            ExamPresentationModeChanged?.Invoke(this, true);
        }
        catch (Exception ex)
        {
            CleanupExamScope();
            CurrentScreen = ActiveScreen.Launcher;
            ExamPresentationModeChanged?.Invoke(this, false);
            Launcher.ValidationMessage = ex.Message;
        }
    }

    private async void OnExamCompletedOrExited(object? sender, ExamDiagnosticReport? report)
    {
        try
        {
            ExamPresentationModeChanged?.Invoke(this, false);
            CleanupExamScope();

            if (report is not null)
            {
                await Analytics.LoadSessionsAsync(report);
                CurrentScreen = ActiveScreen.Results;
            }
            else
            {
                CurrentScreen = ActiveScreen.Launcher;
                await Launcher.LoadAsync();
            }
        }
        catch (Exception ex)
        {
            CurrentScreen = ActiveScreen.Launcher;
            Launcher.ValidationMessage = $"تعذّر عرض النتيجة: {ex.Message}";
        }
    }

    private void CleanupExamScope()
    {
        if (ActiveExamViewModel is not null)
        {
            ActiveExamViewModel.RequestExitExamView -= OnExamCompletedOrExited;
            ActiveExamViewModel.Dispose();
            ActiveExamViewModel = null;
        }
        _activeExamScope?.Dispose();
        _activeExamScope = null;
    }
}
