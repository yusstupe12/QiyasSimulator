using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.App.ViewModels;

public sealed partial class ExamLauncherViewModel : ObservableObject
{
    private const string ExamineeNameSettingKey = "ExamineeName";
    private const string AllSourcesLabel = "جميع المصادر";

    private readonly IBlueprintRepository _blueprintRepo;
    private readonly IAppSettingsRepository _settingsRepo;
    private readonly IQuestionBankRepository _questionRepo;

    private List<Question> _cachedBankQuestions = new();

    public ExamLauncherViewModel(
        IBlueprintRepository blueprintRepo,
        IAppSettingsRepository settingsRepo,
        IQuestionBankRepository questionRepo)
    {
        _blueprintRepo = blueprintRepo;
        _settingsRepo = settingsRepo;
        _questionRepo = questionRepo;
    }

    public ObservableCollection<ExamBlueprint> Blueprints { get; } = new();
    public ObservableCollection<string> SourceOptions { get; } = new();

    [ObservableProperty] private ExamBlueprint? _selectedBlueprint;
    [ObservableProperty] private string _examineeName = string.Empty;

    // Exam presentation mode: Strict Hall Simulation vs Guided Practice
    [ObservableProperty] private bool _isStrictMode = true;
    [ObservableProperty] private bool _isPracticeMode;

    // Domain focus selector: All (Mixed) vs Verbal Only vs Quantitative Only
    [ObservableProperty] private bool _isAllDomains = true;
    [ObservableProperty] private bool _isVerbalOnly;
    [ObservableProperty] private bool _isQuantOnly;

    // Optional source filter (visible when > 1 question source exists in SQLite)
    [ObservableProperty] private string _selectedSourceOption = AllSourcesLabel;
    [ObservableProperty] private bool _showSourceFilter;
    [ObservableProperty] private string _bankAvailabilitySummary = string.Empty;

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
        UpdateCustomPanelVisibility();
    }

    partial void OnSelectedSourceOptionChanged(string value)
    {
        RefreshAvailabilitySummary();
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

        // Load bank stats & distinct sources for live counts and source-specific drills
        _cachedBankQuestions = await _questionRepo.GetAllQuestionsAsync();
        var sources = _cachedBankQuestions
            .Select(q => q.SourcePdfName?.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToList();

        string prevSource = SelectedSourceOption;
        SourceOptions.Clear();
        SourceOptions.Add(AllSourcesLabel);
        foreach (string s in sources)
            SourceOptions.Add(s);

        ShowSourceFilter = sources.Count > 1;
        SelectedSourceOption = SourceOptions.Contains(prevSource) ? prevSource : AllSourcesLabel;
        RefreshAvailabilitySummary();
    }

    [RelayCommand]
    private void SelectAllDomains()
    {
        IsAllDomains = true;
        IsVerbalOnly = false;
        IsQuantOnly = false;
        ValidationMessage = string.Empty;
        UpdateCustomPanelVisibility();
        RefreshAvailabilitySummary();
    }

    [RelayCommand]
    private void SelectVerbalOnly()
    {
        IsAllDomains = false;
        IsVerbalOnly = true;
        IsQuantOnly = false;
        ValidationMessage = string.Empty;
        UpdateCustomPanelVisibility();
        RefreshAvailabilitySummary();
    }

    [RelayCommand]
    private void SelectQuantOnly()
    {
        IsAllDomains = false;
        IsVerbalOnly = false;
        IsQuantOnly = true;
        ValidationMessage = string.Empty;
        UpdateCustomPanelVisibility();
        RefreshAvailabilitySummary();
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

    private void UpdateCustomPanelVisibility()
    {
        ShowCustomSectionPanel = SelectedBlueprint?.Name.Contains("مخصص", StringComparison.Ordinal) == true;
    }

    private ExamDomainFocus GetActiveDomainFocus()
    {
        if (IsVerbalOnly) return ExamDomainFocus.VerbalOnly;
        if (IsQuantOnly) return ExamDomainFocus.QuantitativeOnly;
        return ExamDomainFocus.All;
    }

    private string? GetActiveSourceFilter()
    {
        if (string.IsNullOrWhiteSpace(SelectedSourceOption) ||
            string.Equals(SelectedSourceOption, AllSourcesLabel, StringComparison.Ordinal))
            return null;
        return SelectedSourceOption;
    }

    private void RefreshAvailabilitySummary()
    {
        string? src = GetActiveSourceFilter();
        var filtered = string.IsNullOrWhiteSpace(src)
            ? _cachedBankQuestions
            : _cachedBankQuestions.Where(q => string.Equals(q.SourcePdfName, src, StringComparison.OrdinalIgnoreCase)).ToList();

        int verbalCount = filtered.Count(q => string.Equals(q.Domain, "لفظي", StringComparison.OrdinalIgnoreCase));
        int quantCount = filtered.Count(q => string.Equals(q.Domain, "كمي", StringComparison.OrdinalIgnoreCase));

        BankAvailabilitySummary = GetActiveDomainFocus() switch
        {
            ExamDomainFocus.VerbalOnly => ArabicDigits.Convert($"المتوفر للقسم اللفظي: {verbalCount} سؤال"),
            ExamDomainFocus.QuantitativeOnly => ArabicDigits.Convert($"المتوفر للقسم الكمي: {quantCount} سؤال"),
            _ => ArabicDigits.Convert($"البنك المتاح: {quantCount} كمي  •  {verbalCount} لفظي")
        };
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

        var domainFocus = GetActiveDomainFocus();
        string? sourceFilter = GetActiveSourceFilter();

        // Pre-validate availability so user gets an immediate clear Arabic hint if a domain/source has 0 items
        var pool = string.IsNullOrWhiteSpace(sourceFilter)
            ? _cachedBankQuestions
            : _cachedBankQuestions.Where(q => string.Equals(q.SourcePdfName, sourceFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        if (domainFocus == ExamDomainFocus.VerbalOnly &&
            !pool.Any(q => string.Equals(q.Domain, "لفظي", StringComparison.OrdinalIgnoreCase)))
        {
            ValidationMessage = "لا توجد أسئلة لفظية متوفرة في هذا المصدر. استورد أسئلة لفظية أولاً أو اختر «جميع المصادر».";
            return;
        }
        if (domainFocus == ExamDomainFocus.QuantitativeOnly &&
            !pool.Any(q => string.Equals(q.Domain, "كمي", StringComparison.OrdinalIgnoreCase)))
        {
            ValidationMessage = "لا توجد أسئلة كمية متوفرة في هذا المصدر. استورد أسئلة كمية أولاً أو اختر «جميع المصادر».";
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
            DomainFocus = domainFocus,
            SourceFilter = sourceFilter,
            SkipTutorial = mode == ExamMode.GuidedPractice,
            SkipSurvey = mode == ExamMode.GuidedPractice,
            CustomMinutesPerSection = isCustomBlueprint ? Math.Clamp(CustomMinutesPerSection, 1, 240) : null,
            CustomQuestionsPerSection = isCustomBlueprint ? Math.Clamp(CustomQuestionsPerSection, 1, 200) : null
        };

        StartExamRequested?.Invoke(this, options);
    }
}
