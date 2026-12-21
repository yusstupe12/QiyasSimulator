using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;
using QiyasSimulator.Core.Utilities;
using QiyasSimulator.Ingestion.Models;
using QiyasSimulator.Ingestion.Services;

namespace QiyasSimulator.App.ViewModels;

public sealed partial class VerificationItemViewModel : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string SourcePdfName { get; init; } = string.Empty;
    public int PageNumber { get; init; }
    public string ColumnLabel { get; init; } = string.Empty;
    public string MasterImagePath { get; init; } = string.Empty;

    [ObservableProperty] private string _stimulusText = string.Empty;
    [ObservableProperty] private string _domain = "كمي";
    [ObservableProperty] private string _subSkill = "هندسة";
    [ObservableProperty] private int _difficultyTier = 3;
    [ObservableProperty] private string _instructionHeader = "أسئلة الاختيار من متعدد";
    [ObservableProperty] private string _instructionText = string.Empty;
    [ObservableProperty] private string _stemText = string.Empty;
    [ObservableProperty] private string _optionA = string.Empty;
    [ObservableProperty] private string _optionB = string.Empty;
    [ObservableProperty] private string _optionC = string.Empty;
    [ObservableProperty] private string _optionD = string.Empty;
    [ObservableProperty] private string _correctLabel = "أ";
    [ObservableProperty] private string _explanationText = string.Empty;

    [ObservableProperty] private bool _hasDiagram;
    [ObservableProperty] private int _bboxYMin = 150;
    [ObservableProperty] private int _bboxXMin = 150;
    [ObservableProperty] private int _bboxYMax = 520;
    [ObservableProperty] private int _bboxXMax = 850;
    [ObservableProperty] private string? _croppedDiagramRelativePath;
    [ObservableProperty] private string? _croppedDiagramFullPath;

    [ObservableProperty] private bool _needsManualAttention;
    [ObservableProperty] private string? _warningMessage;
    [ObservableProperty] private bool _isApproved;

    public string ListHeader => ArabicDigits.Convert(
        NeedsManualAttention
            ? $"⚠ {ColumnLabel} (مراجعة يدوية)"
            : IsApproved
                ? $"✓ {ColumnLabel} — {Domain}"
                : $"{ColumnLabel} — {Domain}");

    partial void OnIsApprovedChanged(bool value) => OnPropertyChanged(nameof(ListHeader));
    partial void OnNeedsManualAttentionChanged(bool value) => OnPropertyChanged(nameof(ListHeader));
    partial void OnDomainChanged(string value) => OnPropertyChanged(nameof(ListHeader));
}

public sealed partial class ImporterViewModel : ObservableObject
{
    private readonly PdfPageRasterizer _rasterizer;
    private readonly PythonVisionClient _visionClient;
    private readonly DiagramCropper _diagramCropper;
    private readonly IQuestionBankRepository _questionRepo;
    private readonly QuestionPackService _packService;
    private readonly IDataPathProvider _paths;

    private CancellationTokenSource? _extractionCts;
    private TaskCompletionSource<bool>? _pauseTcs;

    public ImporterViewModel(
        PdfPageRasterizer rasterizer,
        PythonVisionClient visionClient,
        DiagramCropper diagramCropper,
        IQuestionBankRepository questionRepo,
        QuestionPackService packService,
        IDataPathProvider paths)
    {
        _rasterizer = rasterizer;
        _visionClient = visionClient;
        _diagramCropper = diagramCropper;
        _questionRepo = questionRepo;
        _packService = packService;
        _paths = paths;

        LayoutModeOptions = VlmSettings.LayoutModeOptions.ToList();
        SelectedLayoutMode = LayoutModeOptions[0]; // AutoSmartCrop (default)
        DomainOptions = ["كمي", "لفظي", "استماع"];
    }

    public ObservableCollection<VerificationItemViewModel> VerificationQueue { get; } = new();
    public List<LayoutModeOption> LayoutModeOptions { get; }
    public List<string> DomainOptions { get; }

    [ObservableProperty] private string _selectedPdfPath = string.Empty;
    [ObservableProperty] private string _selectedFileNameDisplay = string.Empty;
    [ObservableProperty] private int _pdfTotalPages;
    [ObservableProperty] private int _startPage = 1;
    [ObservableProperty] private int _endPage = 10;
    [ObservableProperty] private LayoutModeOption _selectedLayoutMode;
    [ObservableProperty] private bool _cleanFaintWatermarks = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartExtraction))]
    private bool _isRunning;

    public bool CanStartExtraction => !IsRunning && !string.IsNullOrWhiteSpace(SelectedPdfPath);

    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax = 100;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private VerificationItemViewModel? _selectedItem;
    [ObservableProperty] private bool _hasQueueItems;

    public string PauseButtonLabel => IsPaused ? "استئناف" : "إيقاف مؤقت";

    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(PauseButtonLabel));
    partial void OnSelectedPdfPathChanged(string value) => OnPropertyChanged(nameof(CanStartExtraction));

    [RelayCommand]
    private void BrowsePdf()
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختيار ملف الأسئلة",
            Filter = "ملفات المستندات (*.pdf)|*.pdf"
        };

        if (dlg.ShowDialog() != true) return;

        SelectedPdfPath = dlg.FileName;
        SelectedFileNameDisplay = Path.GetFileName(SelectedPdfPath);
        try
        {
            PdfTotalPages = _rasterizer.GetPageCount(SelectedPdfPath);
            StartPage = 1;
            EndPage = PdfTotalPages;
            StatusMessage = ArabicDigits.Convert($"تم اختيار الملف ({SelectedFileNameDisplay}) — عدد الصفحات: {PdfTotalPages}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذّر قراءة الملف: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task TestVisionEngineAsync()
    {
        StatusMessage = "جارٍ فحص محرك الرؤية المدمج...";
        _visionClient.RefreshDiscovery(forceRediscover: false);
        var info = await _visionClient.CheckHealthAsync();
        StatusMessage = info.Ok
            ? ArabicDigits.Convert($"محرك الرؤية جاهز ✓ ({info.ActiveModeArabic} — {info.InitMs} مللي ثانية، بدون GPU)")
            : $"تعذّر تشغيل محرك الرؤية: {info.ErrorMessage}";
    }

    [RelayCommand]
    private async Task StartExtractionAsync()
    {
        if (IsRunning || string.IsNullOrWhiteSpace(SelectedPdfPath) || !File.Exists(SelectedPdfPath))
            return;

        _visionClient.RefreshDiscovery(forceRediscover: false);
        _extractionCts = new CancellationTokenSource();
        var ct = _extractionCts.Token;
        IsRunning = true;
        IsPaused = false;
        ProgressValue = 0;

        try
        {
            string fileName = Path.GetFileName(SelectedPdfPath);
            StatusMessage = "جارٍ تجهيز الصفحات والقص الذكي بدقة عالية...";

            int safeStart = Math.Max(1, StartPage);
            int safeEnd = PdfTotalPages > 0 ? Math.Clamp(EndPage, 1, PdfTotalPages) : Math.Max(safeStart, EndPage);
            if (safeStart > safeEnd) (safeStart, safeEnd) = (safeEnd, safeStart);
            StartPage = safeStart;
            EndPage = safeEnd;

            var tiles = await _rasterizer.RasterizePagesAsync(
                SelectedPdfPath,
                StartPage,
                EndPage,
                SelectedLayoutMode.Mode,
                1280,
                cleanFaintWatermarks: false,
                ct);

            ProgressMax = Math.Max(1, tiles.Count);

            int processed = 0;
            int skippedNonQuestion = 0;
            int extractedCount = 0;
            string pendingTrailingPassage = string.Empty;
            foreach (var tile in tiles)
            {
                ct.ThrowIfCancellationRequested();

                if (_pauseTcs is not null)
                {
                    StatusMessage = "الاستخراج متوقف مؤقتاً...";
                    await _pauseTcs.Task.WaitAsync(ct);
                }

                StatusMessage = ArabicDigits.Convert($"جارٍ التحليل البصري ({processed + 1} من {tiles.Count})...");
                var outcome = await _visionClient.ExtractTileAsync(tile, CleanFaintWatermarks, ct);

                if (outcome.Succeeded && outcome.ParsedResult is not null)
                {
                    string trailing = outcome.ParsedResult.TrailingStimulusText?.Trim() ?? string.Empty;
                    if (!outcome.ParsedResult.IsQuestionPage || outcome.ParsedResult.Questions.Count == 0)
                    {
                        if (!string.IsNullOrWhiteSpace(trailing))
                        {
                            pendingTrailingPassage = string.IsNullOrWhiteSpace(pendingTrailingPassage)
                                ? trailing
                                : $"{pendingTrailingPassage}\n\n{trailing}";
                        }
                        else
                        {
                            skippedNonQuestion++;
                        }
                    }
                    else
                    {
                        bool consumedPending = false;
                        foreach (var q in outcome.ParsedResult.Questions)
                        {
                            string qStim = !string.IsNullOrWhiteSpace(q.StimulusText)
                                ? q.StimulusText.Trim()
                                : (outcome.ParsedResult.StimulusText?.Trim() ?? string.Empty);
                            if (!string.IsNullOrWhiteSpace(pendingTrailingPassage) &&
                                string.Equals(q.SubSkill, "استيعاب المقروء", StringComparison.OrdinalIgnoreCase))
                            {
                                if (string.IsNullOrWhiteSpace(qStim))
                                {
                                    qStim = pendingTrailingPassage;
                                    consumedPending = true;
                                }
                                else if (!qStim.Contains(pendingTrailingPassage[..Math.Min(35, pendingTrailingPassage.Length)], StringComparison.Ordinal) &&
                                         (qStim.StartsWith("2", StringComparison.Ordinal) || qStim.StartsWith("٢", StringComparison.Ordinal)))
                                {
                                    qStim = $"{pendingTrailingPassage}\n\n{qStim}";
                                    consumedPending = true;
                                }
                            }
                            var vm = CreateVerificationItem(fileName, tile, qStim, q);
                            VerificationQueue.Add(vm);
                            SelectedItem ??= vm;
                            extractedCount++;
                        }
                        if (consumedPending || !string.IsNullOrWhiteSpace(outcome.ParsedResult.StimulusText))
                            pendingTrailingPassage = string.Empty;
                        if (!string.IsNullOrWhiteSpace(trailing))
                            pendingTrailingPassage = trailing;
                    }
                }
                else
                {
                    var manualItem = new VerificationItemViewModel
                    {
                        SourcePdfName = fileName,
                        PageNumber = tile.PageNumber,
                        ColumnLabel = tile.ColumnLabel,
                        MasterImagePath = tile.MasterImagePath,
                        NeedsManualAttention = true,
                        WarningMessage = outcome.ErrorMessage ?? "تعذّر الاستخراج التلقائي لهذه الصفحة — يمكنك إدخال السؤال وقص الرسم يدوياً."
                    };
                    VerificationQueue.Add(manualItem);
                    SelectedItem ??= manualItem;
                }

                HasQueueItems = VerificationQueue.Count > 0;
                processed++;
                ProgressValue = processed;
            }

            string skipNote = skippedNonQuestion > 0 ? $" (تم تخطي {skippedNonQuestion} صفحة غلاف/بدون أسئلة)" : string.Empty;
            StatusMessage = ArabicDigits.Convert($"اكتمل الاستخراج — {extractedCount} سؤال جاهز للمراجعة والاعتماد{skipNote}.");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "تم إلغاء عملية الاستخراج.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"حدث خطأ أثناء الاستخراج: {ex.Message}";
        }
        finally
        {
            // Release worker memory immediately after batch completes (budget-PC friendly!)
            _visionClient.StopWorker();
            IsRunning = false;
            IsPaused = false;
            _pauseTcs = null;
            _extractionCts?.Dispose();
            _extractionCts = null;
        }
    }

    private VerificationItemViewModel CreateVerificationItem(
        string fileName,
        RasterizedTile tile,
        string stimulusText,
        VlmExtractedQuestionDto dto)
    {
        bool hasBbox = dto.DiagramBbox is { Length: 4 };
        int ymin = hasBbox ? Math.Clamp(dto.DiagramBbox![0], 0, 1000) : 150;
        int xmin = hasBbox ? Math.Clamp(dto.DiagramBbox![1], 0, 1000) : 150;
        int ymax = hasBbox ? Math.Clamp(dto.DiagramBbox![2], 0, 1000) : 520;
        int xmax = hasBbox ? Math.Clamp(dto.DiagramBbox![3], 0, 1000) : 850;

        // Filter out false-positive publisher/book-stack corner logos or whole-card boxes
        if (hasBbox && DiagramCropper.IsLikelyPublisherLogoBbox(ymin, xmin, ymax, xmax, tile.MasterWidth, tile.MasterHeight))
        {
            hasBbox = false;
        }

        string? croppedRel = null;
        string? croppedFull = null;
        if (hasBbox)
        {
            croppedRel = _diagramCropper.CropFromNormalizedBbox(tile.MasterImagePath, ymin, xmin, ymax, xmax, safetyMarginPx: 12);
            if (!string.IsNullOrWhiteSpace(croppedRel))
                croppedFull = _paths.ResolveAssetFullPath(croppedRel);
            else
                hasBbox = false;
        }

        string normalizedKey = JsonLatexSanitizer.NormalizeArabicLabelOrEmpty(dto.CorrectLabel);
        bool keyUnknown = string.IsNullOrEmpty(normalizedKey);

        return new VerificationItemViewModel
        {
            SourcePdfName = fileName,
            PageNumber = tile.PageNumber,
            ColumnLabel = tile.ColumnLabel,
            MasterImagePath = tile.MasterImagePath,
            StimulusText = stimulusText,
            Domain = dto.Domain,
            SubSkill = dto.SubSkill,
            DifficultyTier = Math.Clamp(dto.Difficulty, 1, 5),
            InstructionHeader = dto.InstructionHeader,
            StemText = dto.Stem,
            OptionA = dto.OptionA,
            OptionB = dto.OptionB,
            OptionC = dto.OptionC,
            OptionD = dto.OptionD,
            CorrectLabel = keyUnknown ? "أ" : normalizedKey,
            ExplanationText = dto.Explanation,
            HasDiagram = hasBbox,
            BboxYMin = ymin,
            BboxXMin = xmin,
            BboxYMax = ymax,
            BboxXMax = xmax,
            CroppedDiagramRelativePath = croppedRel,
            CroppedDiagramFullPath = croppedFull,
            NeedsManualAttention = keyUnknown,
            WarningMessage = keyUnknown ? "يرجى التأكد من مفتاح الإجابة الصحيح قبل الاعتماد." : null
        };
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (!IsRunning) return;
        if (!IsPaused)
        {
            _pauseTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IsPaused = true;
        }
        else
        {
            IsPaused = false;
            _pauseTcs?.TrySetResult(true);
            _pauseTcs = null;
        }
    }

    [RelayCommand]
    private void CancelExtraction()
    {
        _pauseTcs?.TrySetCanceled();
        _extractionCts?.Cancel();
    }

    [RelayCommand]
    private void ReCropSelectedDiagram()
    {
        if (SelectedItem is null || !SelectedItem.HasDiagram) return;

        string? rel = _diagramCropper.CropFromNormalizedBbox(
            SelectedItem.MasterImagePath,
            SelectedItem.BboxYMin,
            SelectedItem.BboxXMin,
            SelectedItem.BboxYMax,
            SelectedItem.BboxXMax,
            safetyMarginPx: 12);

        SelectedItem.CroppedDiagramRelativePath = rel;
        SelectedItem.CroppedDiagramFullPath = string.IsNullOrWhiteSpace(rel)
            ? null
            : _paths.ResolveAssetFullPath(rel);
    }

    [RelayCommand]
    private async Task ApproveSelectedAsync()
    {
        if (SelectedItem is null) return;
        await SaveVerificationItemAsync(SelectedItem);
        StatusMessage = "تم اعتماد السؤال وحفظه بنجاح.";

        int idx = VerificationQueue.IndexOf(SelectedItem);
        var next = VerificationQueue.Skip(idx + 1).FirstOrDefault(i => !i.IsApproved)
                   ?? VerificationQueue.FirstOrDefault(i => !i.IsApproved);
        if (next is not null) SelectedItem = next;
    }

    [RelayCommand]
    private async Task ApproveAllAsync()
    {
        int count = 0;
        foreach (var item in VerificationQueue.Where(i => !i.IsApproved && !string.IsNullOrWhiteSpace(i.StemText)).ToList())
        {
            await SaveVerificationItemAsync(item);
            count++;
        }
        StatusMessage = ArabicDigits.Convert($"تم اعتماد وحفظ {count} سؤال بنجاح.");
    }

    [RelayCommand]
    private void DiscardSelected()
    {
        if (SelectedItem is null) return;
        int idx = VerificationQueue.IndexOf(SelectedItem);
        VerificationQueue.Remove(SelectedItem);
        HasQueueItems = VerificationQueue.Count > 0;
        SelectedItem = VerificationQueue.Count > 0
            ? VerificationQueue[Math.Clamp(idx, 0, VerificationQueue.Count - 1)]
            : null;
    }

    private readonly Dictionary<string, long> _savedStimulusCache = new(StringComparer.Ordinal);

    private async Task SaveVerificationItemAsync(VerificationItemViewModel item)
    {
        if (item.IsApproved) return;

        long? stimulusId = null;
        string trimmedStim = item.StimulusText.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedStim))
        {
            if (_savedStimulusCache.TryGetValue(trimmedStim, out long cachedId))
            {
                stimulusId = cachedId;
            }
            else
            {
                long newId = await _questionRepo.SaveStimulusAsync(new Stimulus
                {
                    Type = StimulusType.ReadingPassage,
                    Title = "نص استيعاب مقروء",
                    ContentArabic = trimmedStim
                });
                _savedStimulusCache[trimmedStim] = newId;
                stimulusId = newId;
            }
        }

        string? diagPath = item.HasDiagram ? item.CroppedDiagramRelativePath : null;
        if (item.HasDiagram && string.IsNullOrWhiteSpace(diagPath) && File.Exists(item.MasterImagePath))
        {
            diagPath = _diagramCropper.CropFromNormalizedBbox(
                item.MasterImagePath, item.BboxYMin, item.BboxXMin, item.BboxYMax, item.BboxXMax, 12);
            item.CroppedDiagramRelativePath = diagPath;
        }

        var options = new List<QuestionOption>(4);
        void AddOpt(string lbl, int order, string rawText)
        {
            string t = rawText.Trim();
            if (!string.IsNullOrWhiteSpace(t))
                options.Add(new QuestionOption { Label = lbl, OptionOrder = order, OptionText = t });
        }
        AddOpt("أ", 1, item.OptionA);
        AddOpt("ب", 2, item.OptionB);
        AddOpt("ج", 3, item.OptionC);
        AddOpt("د", 4, item.OptionD);
        if (options.Count == 0)
            options.Add(new QuestionOption { Label = "أ", OptionOrder = 1, OptionText = "—" });

        var question = new Question
        {
            StimulusId = stimulusId,
            Domain = string.IsNullOrWhiteSpace(item.Domain) ? "كمي" : item.Domain.Trim(),
            SubSkill = string.IsNullOrWhiteSpace(item.SubSkill) ? "عام" : item.SubSkill.Trim(),
            DifficultyTier = Math.Clamp(item.DifficultyTier, 1, 5),
            IrtDifficultyB = (item.DifficultyTier - 3) * 0.6,
            InstructionHeader = string.IsNullOrWhiteSpace(item.InstructionHeader) ? "أسئلة الاختيار من متعدد" : item.InstructionHeader.Trim(),
            InstructionText = item.InstructionText.Trim(),
            StemText = item.StemText.Trim(),
            DiagramPath = diagPath,
            CorrectOptionLabel = JsonLatexSanitizer.NormalizeArabicLabel(item.CorrectLabel),
            ExplanationText = item.ExplanationText.Trim(),
            SourcePdfName = item.SourcePdfName,
            CreatedAt = DateTime.UtcNow,
            Options = options
        };

        await _questionRepo.SaveQuestionAsync(question);
        item.IsApproved = true;
        item.NeedsManualAttention = false;
    }

    [RelayCommand]
    private async Task ImportQuestionPackAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "استيراد نسخة احتياطية للأسئلة",
            Filter = "ملفات الحزم (*.zip;*.json)|*.zip;*.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            int count = await _packService.ImportAsync(dlg.FileName);
            StatusMessage = ArabicDigits.Convert($"تم استيراد {count} سؤال بنجاح.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"فشل الاستيراد: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportQuestionPackAsync()
    {
        var dlg = new SaveFileDialog
        {
            Title = "حفظ نسخة احتياطية من بنك الأسئلة",
            Filter = "حزمة مضغوطة (*.zip)|*.zip|ملف بيانات (*.json)|*.json",
            FileName = $"qiyas_questions_{DateTime.Now:yyyyMMdd}.zip"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var all = await _questionRepo.GetAllQuestionsAsync();
            await _packService.ExportAsync(dlg.FileName, all);
            StatusMessage = ArabicDigits.Convert($"تم حفظ {all.Count} سؤال بنجاح.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"فشل الحفظ: {ex.Message}";
        }
    }
}
