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
using QiyasSimulator.Ingestion.Runtime;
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
    private readonly GemmaVlmClient _vlmClient;
    private readonly DiagramCropper _diagramCropper;
    private readonly EmbeddedGemmaRuntime _embeddedRuntime;
    private readonly IQuestionBankRepository _questionRepo;
    private readonly QuestionPackService _packService;
    private readonly IDataPathProvider _paths;

    private CancellationTokenSource? _extractionCts;
    private TaskCompletionSource<bool>? _pauseTcs;

    public ImporterViewModel(
        PdfPageRasterizer rasterizer,
        GemmaVlmClient vlmClient,
        DiagramCropper diagramCropper,
        EmbeddedGemmaRuntime embeddedRuntime,
        IQuestionBankRepository questionRepo,
        QuestionPackService packService,
        IDataPathProvider paths)
    {
        _rasterizer = rasterizer;
        _vlmClient = vlmClient;
        _diagramCropper = diagramCropper;
        _embeddedRuntime = embeddedRuntime;
        _questionRepo = questionRepo;
        _packService = packService;
        _paths = paths;
        _maxInferenceEdgePx = _embeddedRuntime.Hardware.RecommendedMaxImageEdgePx;

        RecommendedModels = [.. VlmSettings.RecommendedSmallModels];
        LayoutModeOptions = VlmSettings.LayoutModeOptions.ToList();
        SelectedLayoutMode = LayoutModeOptions[0]; // AutoSmartCrop (default)
        ServerPresetNames =
        [
            "الخادم المحلي الأول (المنفذ ١١٤٣٤)",
            "الخادم المحلي الثاني (المنفذ ٨٠٨٠)",
            "الخادم المحلي الثالث (المنفذ ١٢٣٤)"
        ];
        SelectedServerPreset = ServerPresetNames[0];
        DomainOptions = ["كمي", "لفظي", "استماع"];
        ImageDetailOptions = ["عالية", "تلقائية", "منخفضة"];
    }

    public ObservableCollection<VerificationItemViewModel> VerificationQueue { get; } = new();
    public List<string> RecommendedModels { get; }
    public List<LayoutModeOption> LayoutModeOptions { get; }
    public List<string> ServerPresetNames { get; }
    public List<string> DomainOptions { get; }
    public List<string> ImageDetailOptions { get; }

    [ObservableProperty] private string _selectedPdfPath = string.Empty;
    [ObservableProperty] private string _selectedFileNameDisplay = string.Empty;
    [ObservableProperty] private int _pdfTotalPages;
    [ObservableProperty] private int _startPage = 1;
    [ObservableProperty] private int _endPage = 10;
    [ObservableProperty] private LayoutModeOption _selectedLayoutMode;
    [ObservableProperty] private bool _cleanFaintWatermarks = true;

    // Advanced VLM settings (hidden inside collapsed Expander by default)
    [ObservableProperty] private string _selectedServerPreset = string.Empty;
    [ObservableProperty] private string _baseUrl = "http://localhost:11434/v1";
    [ObservableProperty] private string _modelName = "gemma4:e2b";
    [ObservableProperty] private bool _useStrictJsonSchema = true;
    [ObservableProperty] private bool _disableThinking = true;
    [ObservableProperty] private string _selectedImageDetailLabel = "عالية";
    [ObservableProperty] private int _maxInferenceEdgePx = 1152;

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

    partial void OnSelectedServerPresetChanged(string value)
    {
        int idx = ServerPresetNames.IndexOf(value);
        if (idx >= 0 && idx < VlmSettings.ServerPresets.Length)
        {
            BaseUrl = VlmSettings.ServerPresets[idx].BaseUrl;
            ModelName = VlmSettings.ServerPresets[idx].DefaultModel;
        }
    }

    private string MapImageDetail() => SelectedImageDetailLabel switch
    {
        "منخفضة" => "low",
        "تلقائية" => "auto",
        _ => "high"
    };

    private VlmSettings BuildSettings() => new()
    {
        BaseUrl = BaseUrl.Trim(),
        Model = ModelName.Trim(),
        UseStrictJsonSchema = UseStrictJsonSchema,
        DisableThinking = DisableThinking,
        ImageDetail = MapImageDetail(),
        MaxInferenceLongestEdgePx = Math.Clamp(MaxInferenceEdgePx, 640, 1600),
        LayoutMode = SelectedLayoutMode.Mode,
        CleanFaintWatermarks = CleanFaintWatermarks
    };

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
            EndPage = Math.Min(PdfTotalPages, 10);
            StatusMessage = ArabicDigits.Convert($"تم اختيار الملف ({SelectedFileNameDisplay}) — عدد الصفحات: {PdfTotalPages}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذّر قراءة الملف: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task TestVlmConnectionAsync()
    {
        StatusMessage = "جارٍ فحص الاتصال بالخادم المحلي...";
        var (_, message, _) = await _vlmClient.TestConnectionAsync(BuildSettings());
        StatusMessage = ArabicDigits.Convert(message);
    }

    [RelayCommand]
    private async Task StartExtractionAsync()
    {
        if (IsRunning || string.IsNullOrWhiteSpace(SelectedPdfPath) || !File.Exists(SelectedPdfPath))
            return;

        _extractionCts = new CancellationTokenSource();
        var ct = _extractionCts.Token;
        IsRunning = true;
        IsPaused = false;
        ProgressValue = 0;

        try
        {
            // Zero-knowledge auto-setup: automatically downloads & starts hardware-matched Gemma 4 E2B if not running!
            VlmSettings settings;
            if (!_embeddedRuntime.IsRunning)
            {
                ProgressMax = 100;
                var setupProgress = new Progress<RuntimeSetupProgress>(p =>
                {
                    StatusMessage = p.StageArabic;
                    ProgressValue = (int)Math.Round(p.Percent);
                });
                var tier = _embeddedRuntime.DetectAnyDownloadedTier() ?? _embeddedRuntime.Hardware.RecommendedTier;
                settings = await _embeddedRuntime.EnsureReadyAndStartAsync(tier, setupProgress, ct);
                settings.LayoutMode = SelectedLayoutMode.Mode;
                settings.CleanFaintWatermarks = CleanFaintWatermarks;
                BaseUrl = settings.BaseUrl;
                ModelName = settings.Model;
            }
            else
            {
                settings = _embeddedRuntime.BuildActiveVlmSettings();
                settings.LayoutMode = SelectedLayoutMode.Mode;
                settings.CleanFaintWatermarks = CleanFaintWatermarks;
            }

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
                settings.LayoutMode,
                settings.MaxInferenceLongestEdgePx,
                settings.CleanFaintWatermarks,
                ct);

            ProgressMax = Math.Max(1, tiles.Count);

            int processed = 0;
            int skippedNonQuestion = 0;
            int extractedCount = 0;
            foreach (var tile in tiles)
            {
                ct.ThrowIfCancellationRequested();

                if (_pauseTcs is not null)
                {
                    StatusMessage = "الاستخراج متوقف مؤقتاً...";
                    await _pauseTcs.Task.WaitAsync(ct);
                }

                StatusMessage = ArabicDigits.Convert($"جارٍ استخراج الأسئلة ({processed + 1} من {tiles.Count})...");
                var outcome = await _vlmClient.ExtractTileAsync(tile, settings, ct);

                if (outcome.Succeeded && outcome.ParsedResult is not null)
                {
                    if (!outcome.ParsedResult.IsQuestionPage || outcome.ParsedResult.Questions.Count == 0)
                    {
                        skippedNonQuestion++;
                    }
                    else
                    {
                        foreach (var q in outcome.ParsedResult.Questions)
                        {
                            var vm = CreateVerificationItem(fileName, tile, outcome.ParsedResult.StimulusText, q);
                            VerificationQueue.Add(vm);
                            SelectedItem ??= vm;
                            extractedCount++;
                        }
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
                        WarningMessage = "تعذّر الاستخراج التلقائي لهذه الصفحة — يمكنك إدخال السؤال وقص الرسم يدوياً."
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

    private async Task SaveVerificationItemAsync(VerificationItemViewModel item)
    {
        if (item.IsApproved) return;

        long? stimulusId = null;
        if (!string.IsNullOrWhiteSpace(item.StimulusText))
        {
            stimulusId = await _questionRepo.SaveStimulusAsync(new Stimulus
            {
                Type = StimulusType.ReadingPassage,
                Title = "نص استيعاب مقروء",
                ContentArabic = item.StimulusText.Trim()
            });
        }

        string? diagPath = item.HasDiagram ? item.CroppedDiagramRelativePath : null;
        if (item.HasDiagram && string.IsNullOrWhiteSpace(diagPath) && File.Exists(item.MasterImagePath))
        {
            diagPath = _diagramCropper.CropFromNormalizedBbox(
                item.MasterImagePath, item.BboxYMin, item.BboxXMin, item.BboxYMax, item.BboxXMax, 12);
            item.CroppedDiagramRelativePath = diagPath;
        }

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
            Options =
            [
                new QuestionOption { Label = "أ", OptionOrder = 1, OptionText = item.OptionA.Trim() },
                new QuestionOption { Label = "ب", OptionOrder = 2, OptionText = item.OptionB.Trim() },
                new QuestionOption { Label = "ج", OptionOrder = 3, OptionText = item.OptionC.Trim() },
                new QuestionOption { Label = "د", OptionOrder = 4, OptionText = item.OptionD.Trim() }
            ]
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
