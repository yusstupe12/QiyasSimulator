using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Studio.ViewModels;

public sealed partial class DraftSectionViewModel : ObservableObject
{
    [ObservableProperty] private int _sectionOrder = 1;
    [ObservableProperty] private string _title = "القسم الأول: كمي";
    [ObservableProperty] private string _selectedDomainMode = "كمي";
    [ObservableProperty] private int _durationMinutes = 25;
    [ObservableProperty] private int _questionCount = 24;
    [ObservableProperty] private bool _allowFormulas = true;
    [ObservableProperty] private bool _allowReview = true;

    public static List<string> DomainModes => ["كمي", "لفظي", "مشترك (كمي ولفظي)", "استماع"];
}

public sealed partial class BlueprintBuilderViewModel : ObservableObject
{
    private readonly IBlueprintRepository _blueprintRepo;

    public BlueprintBuilderViewModel(IBlueprintRepository blueprintRepo)
    {
        _blueprintRepo = blueprintRepo;
        ResetDraft();
    }

    public ObservableCollection<ExamBlueprint> ExistingBlueprints { get; } = new();
    public ObservableCollection<DraftSectionViewModel> DraftSections { get; } = new();

    [ObservableProperty] private ExamBlueprint? _selectedExisting;
    [ObservableProperty] private string _newBlueprintName = string.Empty;
    [ObservableProperty] private int _tutorialMinutes = 10;
    [ObservableProperty] private int _surveyMinutes = 5;
    [ObservableProperty] private bool _isAdaptiveMst = true;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public async Task LoadAsync()
    {
        long? prevId = SelectedExisting?.Id;
        var list = await _blueprintRepo.GetAllBlueprintsAsync();
        ExistingBlueprints.Clear();
        foreach (var bp in list) ExistingBlueprints.Add(bp);
        SelectedExisting = ExistingBlueprints.FirstOrDefault(b => b.Id == prevId) ?? ExistingBlueprints.FirstOrDefault();
    }

    private void ResetDraft()
    {
        NewBlueprintName = string.Empty;
        TutorialMinutes = 10;
        SurveyMinutes = 5;
        IsAdaptiveMst = true;
        DraftSections.Clear();
        DraftSections.Add(new DraftSectionViewModel
        {
            SectionOrder = 1,
            Title = "القسم الأول: كمي",
            SelectedDomainMode = "كمي",
            DurationMinutes = 25,
            QuestionCount = 24,
            AllowFormulas = true,
            AllowReview = true
        });
    }

    [RelayCommand]
    private void AddDraftSection()
    {
        int next = DraftSections.Count + 1;
        bool isOdd = next % 2 == 1;
        DraftSections.Add(new DraftSectionViewModel
        {
            SectionOrder = next,
            Title = $"القسم {next}",
            SelectedDomainMode = isOdd ? "كمي" : "لفظي",
            DurationMinutes = 25,
            QuestionCount = 24,
            AllowFormulas = isOdd,
            AllowReview = true
        });
    }

    [RelayCommand]
    private void RemoveDraftSection(DraftSectionViewModel? section)
    {
        if (section is null || DraftSections.Count <= 1) return;
        DraftSections.Remove(section);
        for (int i = 0; i < DraftSections.Count; i++)
            DraftSections[i].SectionOrder = i + 1;
    }

    [RelayCommand]
    private async Task SaveNewBlueprintAsync()
    {
        if (string.IsNullOrWhiteSpace(NewBlueprintName))
        {
            StatusMessage = "يرجى كتابة اسم النموذج أولاً.";
            return;
        }

        var bp = new ExamBlueprint
        {
            Name = NewBlueprintName.Trim(),
            Description = "",
            TutorialMinutes = Math.Clamp(TutorialMinutes, 1, 30),
            SurveyMinutes = Math.Clamp(SurveyMinutes, 0, 15),
            IsAdaptiveMst = IsAdaptiveMst,
            Sections = DraftSections.Select((s, idx) =>
            {
                var (secType, filterJson, allowRev) = s.SelectedDomainMode switch
                {
                    "كمي" => (SectionType.Quantitative, "{\"domains\":[\"كمي\"]}", s.AllowReview),
                    "لفظي" => (SectionType.Verbal, "{\"domains\":[\"لفظي\"],\"includeStimulusGroups\":true}", s.AllowReview),
                    "استماع" => (SectionType.Listening, "{\"domains\":[\"استماع\"],\"includeStimulusGroups\":true}", false),
                    _ => (SectionType.Standard, "{\"domains\":[\"كمي\",\"لفظي\"],\"includeStimulusGroups\":true}", s.AllowReview)
                };
                return new BlueprintSection
                {
                    SectionOrder = idx + 1,
                    Title = string.IsNullOrWhiteSpace(s.Title) ? $"القسم {idx + 1}" : s.Title.Trim(),
                    SectionType = secType,
                    DurationMinutes = Math.Clamp(s.DurationMinutes, 1, 120),
                    QuestionCount = Math.Clamp(s.QuestionCount, 1, 100),
                    AllowFormulas = s.AllowFormulas && secType != SectionType.Verbal && secType != SectionType.Listening,
                    AllowReview = allowRev,
                    DomainFilterJson = filterJson
                };
            }).ToList()
        };

        await _blueprintRepo.SaveBlueprintAsync(bp);
        ResetDraft();
        await LoadAsync();
        StatusMessage = "تم حفظ النموذج الجديد وسيظهر فوراً في قائمة الاختبارات بالمحاكي.";
    }

    [RelayCommand]
    private async Task DeleteSelectedBlueprintAsync()
    {
        if (SelectedExisting is null) return;
        if (ExistingBlueprints.Count <= 1)
        {
            StatusMessage = "يجب الإبقاء على نموذج واحد على الأقل.";
            return;
        }
        try
        {
            await _blueprintRepo.DeleteBlueprintAsync(SelectedExisting.Id);
            await LoadAsync();
            StatusMessage = "تم حذف النموذج.";
        }
        catch
        {
            StatusMessage = "لا يمكن حذف نموذج مرتبط بجلسات اختبار سابقة محفوظة.";
        }
    }
}
