using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;
using QiyasSimulator.Core.Utilities;
using QiyasSimulator.Ingestion.Services;

namespace QiyasSimulator.Studio.ViewModels;

public sealed partial class BankManagerViewModel : ObservableObject
{
    private readonly IQuestionBankRepository _questionRepo;
    private readonly QuestionPackService _packService;
    private readonly IDataPathProvider _paths;
    private bool _isLoading;

    public BankManagerViewModel(
        IQuestionBankRepository questionRepo,
        QuestionPackService packService,
        IDataPathProvider paths)
    {
        _questionRepo = questionRepo;
        _packService = packService;
        _paths = paths;

        DomainFilters = ["الكل", "كمي", "لفظي", "استماع"];
        SelectedDomainFilter = "الكل";
        SourceFilters.Add("الكل");
        SelectedSourceFilter = "الكل";
    }

    public ObservableCollection<Question> Questions { get; } = new();
    public ObservableCollection<string> SourceFilters { get; } = new();
    public List<string> DomainFilters { get; }

    public event EventHandler? DatabaseUpdated;

    [ObservableProperty] private string _selectedDomainFilter = "الكل";
    [ObservableProperty] private string _selectedSourceFilter = "الكل";
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private Question? _selectedQuestion;
    [ObservableProperty] private string? _selectedDiagramFullPath;
    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty] private string _editDomain = "كمي";
    [ObservableProperty] private string _editSubSkill = string.Empty;
    [ObservableProperty] private int _editDifficultyTier = 3;
    [ObservableProperty] private string _editInstructionHeader = "أسئلة الاختيار من متعدد";
    [ObservableProperty] private string _editInstructionText = string.Empty;
    [ObservableProperty] private string _editStemText = string.Empty;
    [ObservableProperty] private string _editSourceName = string.Empty;
    [ObservableProperty] private string _editOptionA = string.Empty;
    [ObservableProperty] private string _editOptionB = string.Empty;
    [ObservableProperty] private string _editOptionC = string.Empty;
    [ObservableProperty] private string _editOptionD = string.Empty;
    [ObservableProperty] private string _editCorrectLabel = "أ";
    [ObservableProperty] private string _editExplanationText = string.Empty;

    partial void OnSelectedDomainFilterChanged(string value)
    {
        if (!_isLoading && !string.IsNullOrEmpty(value)) _ = LoadAsync();
    }

    partial void OnSelectedSourceFilterChanged(string value)
    {
        if (!_isLoading && !string.IsNullOrEmpty(value)) _ = LoadAsync();
    }

    partial void OnSelectedQuestionChanged(Question? value)
    {
        if (value is null)
        {
            SelectedDiagramFullPath = null;
            return;
        }

        EditDomain = value.Domain;
        EditSubSkill = value.SubSkill;
        EditDifficultyTier = value.DifficultyTier;
        EditInstructionHeader = value.InstructionHeader;
        EditInstructionText = value.InstructionText;
        EditStemText = value.StemText;
        EditSourceName = value.SourcePdfName ?? string.Empty;
        EditCorrectLabel = value.CorrectOptionLabel;
        EditExplanationText = value.ExplanationText;

        var opts = value.Options.OrderBy(o => o.OptionOrder).ToList();
        EditOptionA = opts.ElementAtOrDefault(0)?.OptionText ?? string.Empty;
        EditOptionB = opts.ElementAtOrDefault(1)?.OptionText ?? string.Empty;
        EditOptionC = opts.ElementAtOrDefault(2)?.OptionText ?? string.Empty;
        EditOptionD = opts.ElementAtOrDefault(3)?.OptionText ?? string.Empty;

        SelectedDiagramFullPath = string.IsNullOrWhiteSpace(value.DiagramPath)
            ? null
            : _paths.ResolveAssetFullPath(value.DiagramPath);
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        try
        {
            var sources = await _questionRepo.GetDistinctSourcesAsync();
            string currentSrc = string.IsNullOrWhiteSpace(SelectedSourceFilter) ? "الكل" : SelectedSourceFilter;
            SourceFilters.Clear();
            SourceFilters.Add("الكل");
            foreach (string s in sources) SourceFilters.Add(s);
            if (!SourceFilters.Contains(currentSrc)) currentSrc = "الكل";
            SelectedSourceFilter = currentSrc;

            long? prevId = SelectedQuestion?.Id;
            var all = await _questionRepo.GetAllQuestionsAsync(SelectedDomainFilter, null, SearchText);
            if (SelectedSourceFilter != "الكل")
                all = all.Where(q => string.Equals(q.SourcePdfName, SelectedSourceFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            Questions.Clear();
            foreach (var q in all) Questions.Add(q);

            SelectedQuestion = Questions.FirstOrDefault(q => q.Id == prevId) ?? Questions.FirstOrDefault();
            StatusMessage = ArabicDigits.Convert($"المعروض: {Questions.Count} سؤال");
        }
        finally
        {
            _isLoading = false;
        }
    }

    [RelayCommand]
    private async Task AddManualQuestionAsync()
    {
        var q = new Question
        {
            Domain = "كمي",
            SubSkill = "جبر",
            DifficultyTier = 3,
            InstructionHeader = "أسئلة الاختيار من متعدد",
            StemText = "إذا كان $٢س + ٤ = ١٠$، فما قيمة $س$؟",
            CorrectOptionLabel = "ب",
            ExplanationText = "$٢س = ٦$ ومنها $س = ٣$.",
            SourcePdfName = SelectedSourceFilter != "الكل" ? SelectedSourceFilter : "إدخال يدوي",
            Options =
            [
                new QuestionOption { Label = "أ", OptionOrder = 1, OptionText = "$٢$" },
                new QuestionOption { Label = "ب", OptionOrder = 2, OptionText = "$٣$" },
                new QuestionOption { Label = "ج", OptionOrder = 3, OptionText = "$٤$" },
                new QuestionOption { Label = "د", OptionOrder = 4, OptionText = "$٥$" }
            ]
        };

        await _questionRepo.SaveQuestionAsync(q);
        await LoadAsync();
        SelectedQuestion = Questions.FirstOrDefault(x => x.Id == q.Id);
        StatusMessage = "تمت إضافة سؤال جديد.";
        DatabaseUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void AttachDiagramImage()
    {
        if (SelectedQuestion is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "اختيار صورة رسم هندسي",
            Filter = "صور (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
        };
        if (dlg.ShowDialog() != true) return;

        string dest = Path.Combine(_paths.DiagramsDirectory, $"{Guid.NewGuid():N}{Path.GetExtension(dlg.FileName)}");
        File.Copy(dlg.FileName, dest, overwrite: true);
        SelectedQuestion.DiagramPath = _paths.MakeRelativeAssetPath(dest);
        SelectedDiagramFullPath = dest;
        StatusMessage = "تم إرفاق الصورة — اضغط «حفظ التعديلات» لتثبيتها.";
    }

    [RelayCommand]
    private async Task SaveSelectedAsync()
    {
        if (SelectedQuestion is null) return;

        SelectedQuestion.Domain = EditDomain.Trim();
        SelectedQuestion.SubSkill = EditSubSkill.Trim();
        SelectedQuestion.DifficultyTier = Math.Clamp(EditDifficultyTier, 1, 5);
        SelectedQuestion.InstructionHeader = EditInstructionHeader.Trim();
        SelectedQuestion.InstructionText = EditInstructionText.Trim();
        SelectedQuestion.StemText = EditStemText.Trim();
        SelectedQuestion.SourcePdfName = EditSourceName.Trim();
        SelectedQuestion.CorrectOptionLabel = JsonLatexSanitizer.NormalizeArabicLabel(EditCorrectLabel);
        SelectedQuestion.ExplanationText = EditExplanationText.Trim();

        string[] labels = ["أ", "ب", "ج", "د"];
        string[] texts = [EditOptionA, EditOptionB, EditOptionC, EditOptionD];
        for (int i = 0; i < 4; i++)
        {
            if (i < SelectedQuestion.Options.Count)
            {
                SelectedQuestion.Options[i].Label = labels[i];
                SelectedQuestion.Options[i].OptionOrder = i + 1;
                SelectedQuestion.Options[i].OptionText = texts[i].Trim();
            }
            else
            {
                SelectedQuestion.Options.Add(new QuestionOption
                {
                    QuestionId = SelectedQuestion.Id,
                    Label = labels[i],
                    OptionOrder = i + 1,
                    OptionText = texts[i].Trim()
                });
            }
        }

        await _questionRepo.UpdateQuestionAsync(SelectedQuestion);
        await LoadAsync();
        StatusMessage = "تم حفظ التعديلات في قاعدة البيانات.";
        DatabaseUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedQuestion is null) return;
        try
        {
            await _questionRepo.DeleteQuestionAsync(SelectedQuestion.Id);
            await LoadAsync();
            StatusMessage = "تم حذف السؤال.";
            DatabaseUpdated?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            StatusMessage = "لا يمكن حذف هذا السؤال لارتباطه بجلسة اختبار سابقة محفوظة.";
        }
    }

    [RelayCommand]
    private async Task DeleteFilteredSourceAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedSourceFilter) || SelectedSourceFilter == "الكل")
        {
            StatusMessage = "اختر مصدراً محدداً من قائمة المصادر لحذفه.";
            return;
        }
        try
        {
            int deleted = await _questionRepo.DeleteQuestionsBySourceAsync(SelectedSourceFilter);
            _isLoading = true;
            SelectedSourceFilter = "الكل";
            _isLoading = false;
            await LoadAsync();
            StatusMessage = ArabicDigits.Convert($"تم حذف {deleted} سؤال من المصدر المحدد.");
            DatabaseUpdated?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            StatusMessage = "تعذّر حذف بعض الأسئلة لارتباطها بجلسات اختبار محفوظة.";
        }
    }

    [RelayCommand]
    private async Task ImportPackAsync()
    {
        var dlg = new OpenFileDialog { Filter = "حزم الأسئلة (*.zip;*.json)|*.zip;*.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            int count = await _packService.ImportAsync(dlg.FileName);
            await LoadAsync();
            StatusMessage = ArabicDigits.Convert($"تم استيراد {count} سؤال من الحزمة.");
            DatabaseUpdated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            StatusMessage = $"فشل استيراد الحزمة: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportPackAsync()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "حزمة مضغوطة (*.zip)|*.zip|ملف JSON (*.json)|*.json",
            FileName = $"qiyas_source_pack_{DateTime.Now:yyyyMMdd}.zip"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            await _packService.ExportAsync(dlg.FileName, Questions, SelectedSourceFilter == "الكل" ? "بنك قياس" : SelectedSourceFilter);
            StatusMessage = ArabicDigits.Convert($"تم تصدير {Questions.Count} سؤال بنجاح.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"فشل تصدير الحزمة: {ex.Message}";
        }
    }
}
