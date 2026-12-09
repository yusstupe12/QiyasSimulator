using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.App.ViewModels;

public sealed partial class ExamLauncherViewModel : ObservableObject
{
    private const string ExamineeNameSettingKey = "ExamineeName";

    private readonly IBlueprintRepository _blueprintRepo;
    private readonly IAppSettingsRepository _settingsRepo;

    public ExamLauncherViewModel(
        IBlueprintRepository blueprintRepo,
        IAppSettingsRepository settingsRepo)
    {
        _blueprintRepo = blueprintRepo;
        _settingsRepo = settingsRepo;
    }

    public ObservableCollection<ExamBlueprint> Blueprints { get; } = new();

    [ObservableProperty] private ExamBlueprint? _selectedBlueprint;
    [ObservableProperty] private string _examineeName = string.Empty;
    [ObservableProperty] private bool _isStrictMode = true;
    [ObservableProperty] private bool _isPracticeMode;
    [ObservableProperty] private bool _showCustomSectionPanel;
    [ObservableProperty] private int _customMinutesPerSection = 15;
    [ObservableProperty] private int _customQuestionsPerSection = 10;
    [ObservableProperty] private string _validationMessage = string.Empty;

    public event EventHandler<ExamStartOptions>? StartExamRequested;

    partial void OnIsStrictModeChanged(bool value)
    {
        if (value) IsPracticeMode = false;
    }

    partial void OnIsPracticeModeChanged(bool value)
    {
        if (value) IsStrictMode = false;
    }

    partial void OnSelectedBlueprintChanged(ExamBlueprint? value)
    {
        // Reveal simple custom section pickers ONLY when "قسم تدريبي مخصص" is chosen
        ShowCustomSectionPanel = value?.Name.Contains("مخصص", StringComparison.Ordinal) == true;
    }

    partial void OnExamineeNameChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !string.IsNullOrEmpty(ValidationMessage))
            ValidationMessage = string.Empty;
    }

    public async Task LoadAsync()
    {
        string? savedName = await _settingsRepo.GetAsync(ExamineeNameSettingKey);
        if (savedName is not null && string.IsNullOrEmpty(ExamineeName))
        {
            ExamineeName = savedName;
        }

        var list = await _blueprintRepo.GetAllBlueprintsAsync();
        long? prevId = SelectedBlueprint?.Id;

        Blueprints.Clear();
        foreach (var bp in list)
            Blueprints.Add(bp);

        SelectedBlueprint = Blueprints.FirstOrDefault(b => b.Id == prevId) ?? Blueprints.FirstOrDefault();
    }

    [RelayCommand]
    private void SelectStrictMode()
    {
        IsStrictMode = true;
        IsPracticeMode = false;
    }

    [RelayCommand]
    private void SelectPracticeMode()
    {
        IsPracticeMode = true;
        IsStrictMode = false;
    }

    [RelayCommand]
    private async Task LaunchExamAsync()
    {
        if (SelectedBlueprint is null)
        {
            ValidationMessage = "يرجى اختيار الاختبار أولاً.";
            return;
        }

        string typedName = ExamineeName.Trim();
        if (string.IsNullOrWhiteSpace(typedName))
        {
            ValidationMessage = "يرجى كتابة اسمك قبل بدء الاختبار.";
            return;
        }

        ValidationMessage = string.Empty;

        // Persist student's name in SQLite AppSettings for future sessions
        await _settingsRepo.SetAsync(ExamineeNameSettingKey, typedName);

        var mode = IsStrictMode ? ExamMode.StrictHallSimulation : ExamMode.GuidedPractice;
        bool isCustomBlueprint = ShowCustomSectionPanel;

        var options = new ExamStartOptions
        {
            Blueprint = SelectedBlueprint,
            ExamineeName = typedName,
            Mode = mode,
            SkipTutorial = mode == ExamMode.GuidedPractice,
            SkipSurvey = mode == ExamMode.GuidedPractice,
            CustomMinutesPerSection = isCustomBlueprint ? Math.Clamp(CustomMinutesPerSection, 1, 120) : null,
            CustomQuestionsPerSection = isCustomBlueprint ? Math.Clamp(CustomQuestionsPerSection, 1, 60) : null
        };

        StartExamRequested?.Invoke(this, options);
    }
}
