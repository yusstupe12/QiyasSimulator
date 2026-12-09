using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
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

namespace QiyasSimulator.Studio.ViewModels;

public sealed partial class StudioVerificationItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string SourceName { get; init; } = string.Empty;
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
                ? $"✓ {ColumnLabel} — {Domain} ({SubSkill})"
                : $"{ColumnLabel} — {Domain} ({SubSkill})");

    partial void OnIsApprovedChanged(bool value) => OnPropertyChanged(nameof(ListHeader));
    partial void OnNeedsManualAttentionChanged(bool value) => OnPropertyChanged(nameof(ListHeader));
    partial void OnDomainChanged(string value) => OnPropertyChanged(nameof(ListHeader));
    partial void OnSubSkillChanged(string value) => OnPropertyChanged(nameof(ListHeader));
}

public sealed partial class SourcingViewModel : ObservableObject
{
    private readonly PdfPageRasterizer _rasterizer;
    private readonly GemmaVlmClient _vlmClient;
    private readonly DiagramCropper _diagramCropper;
    private readonly EmbeddedGemmaRuntime _embeddedRuntime;
    private readonly IQuestionBankRepository _questionRepo;
    private readonly IDataPathProvider _paths;

    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _setupCts;
    private TaskCompletionSource<bool>? _pauseTcs;
    private readonly StringBuilder _logBuilder = new();
    private readonly object _logLock = new();

    public SourcingViewModel(
        PdfPageRasterizer rasterizer,
        GemmaVlmClient vlmClient,
        DiagramCropper diagramCropper,
        EmbeddedGemmaRuntime embeddedRuntime,
        IQuestionBankRepository questionRepo,
        IDataPathProvider paths)
    {
        _rasterizer = rasterizer;
        _vlmClient = vlmClient;
        _diagramCropper = diagramCropper;
        _embeddedRuntime = embeddedRuntime;
        _questionRepo = questionRepo;
        _paths = paths;

        _embeddedRuntime.LogLineEmitted += (_, line) => AppendLog(line);

        ModelTiers = GemmaModelCatalog.AllTiers.ToList();
        var alreadyDownloaded = _embeddedRuntime.DetectAnyDownloadedTier();
        SelectedModelTier = ModelTiers.First(t => t.Tier == (alreadyDownloaded ?? _embeddedRuntime.Hardware.RecommendedTier));
        HardwareSummaryText = _embeddedRuntime.Hardware.SummaryArabic;
        MaxInferenceEdgePx = _embeddedRuntime.Hardware.RecommendedMaxImageEdgePx;

        foreach (string m in VlmSettings.RecommendedSmallModels)
            AvailableModels.Add(m);

        ServerPresetNames = VlmSettings.ServerPresets.Select(p => p.Name).ToList();
        SelectedServerPreset = ServerPresetNames[0];
        LayoutModeOptions = VlmSettings.LayoutModeOptions.ToList();
        SelectedLayoutMode = LayoutModeOptions[0]; // AutoSmartCrop (default)
        DomainOptions = ["كمي", "لفظي", "استماع"];
        ImageDetailOptions = ["high", "auto", "low"];

        RefreshRuntimeStatus();
    }

    public ObservableCollection<StudioVerificationItem> Queue { get; } = new();
    public ObservableCollection<string> AvailableModels { get; } = new();
    public List<GemmaModelSpec> ModelTiers { get; }
    public List<LayoutModeOption> LayoutModeOptions { get; }
    public List<string> ServerPresetNames { get; }
    public List<string> DomainOptions { get; }
    public List<string> ImageDetailOptions { get; }

    public event EventHandler? DatabaseUpdated;

    // --- Built-In Zero-Setup Gemma 4 E2B State ---
    [ObservableProperty] private string _hardwareSummaryText = string.Empty;
    [ObservableProperty] private GemmaModelSpec _selectedModelTier;
    [ObservableProperty] private bool _useBuiltInGemma = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleBuiltInEngine))]
    private bool _isSettingUpRuntime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineActionButtonLabel))]
    private bool _isBuiltInEngineRunning;

    [ObservableProperty] private string _engineStatusBadge = "غير مُشغّل";
    [ObservableProperty] private string _runtimeSetupMessage = string.Empty;
    [ObservableProperty] private double _runtimeSetupPercent;
    [ObservableProperty] private bool _isRuntimeSetupIndeterminate;

    public bool CanToggleBuiltInEngine => !IsSettingUpRuntime;

    public string EngineActionButtonLabel
    {
        get
        {
            if (IsSettingUpRuntime) return "جارٍ التجهيز...";
            if (IsBuiltInEngineRunning) return "إيقاف المحرك";
            return _embeddedRuntime.IsTierReadyOnDisk(SelectedModelTier.Tier)
                ? "تشغيل المحرك الآن"
                : "تجهيز وتشغيل المحرك تلقائياً";
        }
    }

    // --- Source Selection (PDF or Images) ---
    [ObservableProperty] private string _selectedPdfPath = string.Empty;
    [ObservableProperty] private List<string> _selectedImageFiles = new();
    [ObservableProperty] private string _sourceSummary = "لم يتم اختيار مصدر بعد (اختر ملف PDF أو صوراً)";
    [ObservableProperty] private string _customSourceTag = string.Empty;
    [ObservableProperty] private bool _isPdfSource;
    [ObservableProperty] private int _pdfTotalPages;
    [ObservableProperty] private int _startPage = 1;
    [ObservableProperty] private int _endPage = 10;
    [ObservableProperty] private LayoutModeOption _selectedLayoutMode;
    [ObservableProperty] private bool _cleanFaintWatermarks = true;

    // --- Advanced External Server Override (hidden inside collapsed Expander) ---
    [ObservableProperty] private string _selectedServerPreset = string.Empty;
    [ObservableProperty] private string _baseUrl = "http://localhost:11434/v1";
    [ObservableProperty] private string _modelName = "gemma4:e2b";
    [ObservableProperty] private bool _useStrictJsonSchema = true;
    [ObservableProperty] private bool _disableThinking = true;
    [ObservableProperty] private string _imageDetail = "high";
    [ObservableProperty] private int _maxInferenceEdgePx = 1024;
    [ObservableProperty] private string _connectionStatus = "غير مختبر";

    // --- Execution State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartExtraction))]
    private bool _isRunning;

    public bool CanStartExtraction => !IsRunning && !IsSettingUpRuntime && (IsPdfSource ? File.Exists(SelectedPdfPath) : SelectedImageFiles.Count > 0);

    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax = 100;
    [ObservableProperty] private string _statusMessage = "اختر ملف PDF أو صوراً ثم اضغط «بدء الاستخراج» — سيعمل Gemma تلقائياً.";
    [ObservableProperty] private string _extractionLog = string.Empty;
    [ObservableProperty] private StudioVerificationItem? _selectedItem;

    public string PauseButtonLabel => IsPaused ? "استئناف" : "إيقاف مؤقت";

    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(PauseButtonLabel));
    partial void OnSelectedPdfPathChanged(string value) => OnPropertyChanged(nameof(CanStartExtraction));
    partial void OnSelectedImageFilesChanged(List<string> value) => OnPropertyChanged(nameof(CanStartExtraction));
    partial void OnIsSettingUpRuntimeChanged(bool value)
    {
        OnPropertyChanged(nameof(EngineActionButtonLabel));
        OnPropertyChanged(nameof(CanStartExtraction));
    }

    partial void OnSelectedModelTierChanged(GemmaModelSpec value)
    {
        RefreshRuntimeStatus();
    }

    partial void OnSelectedServerPresetChanged(string value)
    {
        var preset = VlmSettings.ServerPresets.FirstOrDefault(p => p.Name == value);
        if (!string.IsNullOrEmpty(preset.BaseUrl))
        {
            BaseUrl = preset.BaseUrl;
            ModelName = preset.DefaultModel;
        }
    }

    private void RefreshRuntimeStatus()
    {
        IsBuiltInEngineRunning = _embeddedRuntime.IsRunning;
        bool onDisk = _embeddedRuntime.IsTierReadyOnDisk(SelectedModelTier.Tier);

        EngineStatusBadge = IsBuiltInEngineRunning
            ? "يعمل محلياً ✓"
            : onDisk
                ? "مثبّت وجاهز للتشغيل"
                : "غير مثبّت (تنزيل لمرة واحدة فقط)";

        OnPropertyChanged(nameof(EngineActionButtonLabel));
    }

    private VlmSettings BuildSettings()
    {
        if (UseBuiltInGemma && _embeddedRuntime.IsRunning)
        {
            var s = _embeddedRuntime.BuildActiveVlmSettings();
            s.LayoutMode = SelectedLayoutMode.Mode;
            s.CleanFaintWatermarks = CleanFaintWatermarks;
            s.MaxInferenceLongestEdgePx = Math.Clamp(MaxInferenceEdgePx, 640, 1600);
            s.UseStrictJsonSchema = UseStrictJsonSchema;
            s.DisableThinking = DisableThinking;
            s.ImageDetail = ImageDetail;
            return s;
        }

        return new VlmSettings
        {
            BaseUrl = BaseUrl.Trim(),
            Model = ModelName.Trim(),
            UseStrictJsonSchema = UseStrictJsonSchema,
            DisableThinking = DisableThinking,
            ImageDetail = ImageDetail,
            MaxInferenceLongestEdgePx = Math.Clamp(MaxInferenceEdgePx, 640, 1600),
            LayoutMode = SelectedLayoutMode.Mode,
            CleanFaintWatermarks = CleanFaintWatermarks
        };
    }

    private void AppendLog(string line)
    {
        string snapshot;
        lock (_logLock)
        {
            _logBuilder.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            if (_logBuilder.Length > 14000)
                _logBuilder.Remove(0, _logBuilder.Length - 10000);
            snapshot = _logBuilder.ToString();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            ExtractionLog = snapshot;
        else
            dispatcher.BeginInvoke(() => ExtractionLog = snapshot);
    }

    [RelayCommand]
    private async Task ToggleBuiltInEngineAsync()
    {
        if (IsSettingUpRuntime) return;

        if (_embeddedRuntime.IsRunning)
        {
            _embeddedRuntime.Stop();
            RuntimeSetupMessage = "تم إيقاف محرك Gemma المحلي وتحرير الذاكرة.";
            RefreshRuntimeStatus();
            return;
        }

        await EnsureBuiltInEngineStartedAsync();
    }

    [RelayCommand]
    private void CancelRuntimeSetup()
    {
        _setupCts?.Cancel();
    }

    private async Task<bool> EnsureBuiltInEngineStartedAsync()
    {
        if (_embeddedRuntime.IsRunning && _embeddedRuntime.ActiveTier == SelectedModelTier.Tier)
            return true;

        _setupCts = new CancellationTokenSource();
        IsSettingUpRuntime = true;
        RuntimeSetupPercent = 0;
        IsRuntimeSetupIndeterminate = false;
        RuntimeSetupMessage = "جارٍ التحقق من ملفات المحرك والنموذج...";

        var progress = new Progress<RuntimeSetupProgress>(p =>
        {
            RuntimeSetupMessage = p.StageArabic;
            RuntimeSetupPercent = p.Percent;
            IsRuntimeSetupIndeterminate = p.IsIndeterminate;
        });

        try
        {
            var settings = await _embeddedRuntime.EnsureReadyAndStartAsync(SelectedModelTier.Tier, progress, _setupCts.Token);
            BaseUrl = settings.BaseUrl;
            ModelName = settings.Model;
            StatusMessage = "محرك الذكاء الاصطناعي المحلي جاهز للعمل — يمكنك البدء في استخراج الأسئلة الآن ✓";
            RefreshRuntimeStatus();
            return true;
        }
        catch (OperationCanceledException)
        {
            RuntimeSetupMessage = "تم إيقاف التنزيل مؤقتاً — يمكنك استكماله من نفس النقطة لاحقاً.";
            RefreshRuntimeStatus();
            return false;
        }
        catch (Exception ex)
        {
            RuntimeSetupMessage = $"تعذّر تجهيز المحرك المحلي: {ex.Message}";
            AppendLog($"خطأ التجهيز: {ex.Message}");
            RefreshRuntimeStatus();
            return false;
        }
        finally
        {
            IsSettingUpRuntime = false;
            IsRuntimeSetupIndeterminate = false;
            _setupCts?.Dispose();
            _setupCts = null;
        }
    }

    [RelayCommand]
    private void BrowsePdf()
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختيار ملف PDF لمصدر الأسئلة",
            Filter = "ملفات PDF (*.pdf)|*.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        SelectedImageFiles = new List<string>();
        SelectedPdfPath = dlg.FileName;
        IsPdfSource = true;

        try
        {
            PdfTotalPages = _rasterizer.GetPageCount(SelectedPdfPath);
            StartPage = 1;
            EndPage = Math.Min(PdfTotalPages, 10);
            string name = Path.GetFileName(SelectedPdfPath);
            CustomSourceTag = Path.GetFileNameWithoutExtension(SelectedPdfPath);
            SourceSummary = ArabicDigits.Convert($"ملف PDF: {name} ({PdfTotalPages} صفحة)");
            AppendLog($"تم اختيار ملف PDF: {name} ({PdfTotalPages} صفحة).");
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذّر قراءة ملف PDF: {ex.Message}";
            AppendLog($"خطأ قراءة PDF: {ex.Message}");
        }
        OnPropertyChanged(nameof(CanStartExtraction));
    }

    [RelayCommand]
    private void SelectAllPdfPages()
    {
        if (PdfTotalPages <= 0) return;
        StartPage = 1;
        EndPage = PdfTotalPages;
    }

    [RelayCommand]
    private void BrowseImages()
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختيار صور صفحات أو لقطات شاشة",
            Filter = "ملفات الصور (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

        SelectedPdfPath = string.Empty;
        IsPdfSource = false;
        SelectedImageFiles = dlg.FileNames.ToList();
        CustomSourceTag = Path.GetFileName(Path.GetDirectoryName(dlg.FileNames[0]) ?? "صور مستوردة");
        SourceSummary = ArabicDigits.Convert($"مصدر صور: {SelectedImageFiles.Count} صورة مختارة");
        AppendLog($"تم اختيار {SelectedImageFiles.Count} صورة للاستخراج.");
        OnPropertyChanged(nameof(CanStartExtraction));
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        ConnectionStatus = "جارٍ الفحص...";
        var (ok, message, models) = await _vlmClient.TestConnectionAsync(BuildSettings());
        ConnectionStatus = ok ? "متصل ✓" : "غير متصل ✕";
        StatusMessage = message;
        AppendLog(message);

        if (models.Count > 0)
        {
            foreach (string m in models)
            {
                if (!AvailableModels.Contains(m))
                    AvailableModels.Insert(0, m);
            }
        }
    }

    [RelayCommand]
    private async Task StartExtractionAsync()
    {
        if (!CanStartExtraction) return;

        // Zero-knowledge 1-click flow: automatically download/start built-in Gemma if needed!
        if (UseBuiltInGemma && !_embeddedRuntime.IsRunning)
        {
            bool ready = await EnsureBuiltInEngineStartedAsync();
            if (!ready) return;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsRunning = true;
        IsPaused = false;
        ProgressValue = 0;

        try
        {
            var settings = BuildSettings();
            string sourceLabel = string.IsNullOrWhiteSpace(CustomSourceTag)
                ? (IsPdfSource ? Path.GetFileName(SelectedPdfPath) : "مصدر صور")
                : CustomSourceTag.Trim();

            StatusMessage = "جارٍ تحليل الصفحات والقص الذكي بدقة عالية...";
            AppendLog($"بدء الاستخراج باستخدام {settings.Model} (نمط={SelectedLayoutMode.DisplayNameArabic}، أقصى ضلع={settings.MaxInferenceLongestEdgePx}px، تنظيف العلامات المائية={settings.CleanFaintWatermarks}).");

            int safeStart = Math.Max(1, StartPage);
            int safeEnd = PdfTotalPages > 0 ? Math.Clamp(EndPage, 1, PdfTotalPages) : Math.Max(safeStart, EndPage);
            if (safeStart > safeEnd) (safeStart, safeEnd) = (safeEnd, safeStart);
            StartPage = safeStart;
            EndPage = safeEnd;

            List<RasterizedTile> tiles = IsPdfSource
                ? await _rasterizer.RasterizePagesAsync(SelectedPdfPath, StartPage, EndPage, settings.LayoutMode, settings.MaxInferenceLongestEdgePx, settings.CleanFaintWatermarks, ct)
                : await _rasterizer.PrepareImageFilesAsync(SelectedImageFiles, settings.LayoutMode, settings.MaxInferenceLongestEdgePx, settings.CleanFaintWatermarks, ct);

            ProgressMax = Math.Max(1, tiles.Count);
            AppendLog($"تم تجهيز {tiles.Count} شريحة.");

            int processed = 0;
            int skippedNonQuestion = 0;
            int extractedCount = 0;

            foreach (var tile in tiles)
            {
                ct.ThrowIfCancellationRequested();

                if (_pauseTcs is not null)
                {
                    StatusMessage = $"متوقف مؤقتاً عند {tile.ColumnLabel}...";
                    await _pauseTcs.Task.WaitAsync(ct);
                }

                StatusMessage = ArabicDigits.Convert($"جارٍ التحليل عبر Gemma: {tile.ColumnLabel} ({processed + 1} من {tiles.Count})");
                var outcome = await _vlmClient.ExtractTileAsync(tile, settings, ct);

                if (outcome.Succeeded && outcome.ParsedResult is not null)
                {
                    if (!outcome.ParsedResult.IsQuestionPage || outcome.ParsedResult.Questions.Count == 0)
                    {
                        skippedNonQuestion++;
                        AppendLog($"↷ {tile.ColumnLabel}: صفحة غلاف أو نموذج إجابات بدون أسئلة — تم التخطي تلقائياً.");
                    }
                    else
                    {
                        AppendLog($"✓ {tile.ColumnLabel}: تم استخراج {outcome.ParsedResult.Questions.Count} سؤال{(outcome.Retried ? " (بعد إعادة محاولة)" : "")}.");
                        foreach (var dto in outcome.ParsedResult.Questions)
                        {
                            var item = CreateVerificationItem(sourceLabel, tile, outcome.ParsedResult.StimulusText, dto);
                            Queue.Add(item);
                            SelectedItem ??= item;
                            extractedCount++;
                        }
                    }
                }
                else
                {
                    AppendLog($"⚠ {tile.ColumnLabel}: {outcome.ErrorMessage ?? "تعذّر القراءة"} — أضيف للمراجعة اليدوية.");
                    var manual = new StudioVerificationItem
                    {
                        SourceName = sourceLabel,
                        PageNumber = tile.PageNumber,
                        ColumnLabel = tile.ColumnLabel,
                        MasterImagePath = tile.MasterImagePath,
                        NeedsManualAttention = true,
                        WarningMessage = outcome.ErrorMessage ?? "تعذّر الاستخراج التلقائي لهذه الشريحة — يمكنك الإدخال والقص يدوياً."
                    };
                    Queue.Add(manual);
                    SelectedItem ??= manual;
                }

                processed++;
                ProgressValue = processed;
            }

            string skipNote = skippedNonQuestion > 0 ? $" (تم تخطي {skippedNonQuestion} صفحة غلاف/بدون أسئلة)" : string.Empty;
            StatusMessage = ArabicDigits.Convert($"اكتمل الاستخراج! {extractedCount} سؤال جاهز للمراجعة{skipNote}.");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "تم إلغاء الاستخراج.";
            AppendLog("تم إلغاء العملية.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"خطأ: {ex.Message}";
            AppendLog($"استثناء: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            IsPaused = false;
            _pauseTcs = null;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private StudioVerificationItem CreateVerificationItem(string sourceName, RasterizedTile tile, string stimulusText, VlmExtractedQuestionDto dto)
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

        return new StudioVerificationItem
        {
            SourceName = sourceName,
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
            WarningMessage = keyUnknown ? "المصدر غير محلول ولم يتمكن النموذج من حسم الإجابة — يرجى مراجعة مفتاح الإجابة قبل الاعتماد." : null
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
        _cts?.Cancel();
    }

    [RelayCommand]
    private void DuplicatePageForManualEntry()
    {
        if (SelectedItem is null) return;
        var extra = new StudioVerificationItem
        {
            SourceName = SelectedItem.SourceName,
            PageNumber = SelectedItem.PageNumber,
            ColumnLabel = $"{SelectedItem.ColumnLabel} (سؤال إضافي)",
            MasterImagePath = SelectedItem.MasterImagePath,
            StimulusText = SelectedItem.StimulusText,
            Domain = SelectedItem.Domain,
            SubSkill = SelectedItem.SubSkill
        };
        int idx = Queue.IndexOf(SelectedItem);
        Queue.Insert(idx + 1, extra);
        SelectedItem = extra;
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
        await SaveToSqliteAsync(SelectedItem);
        StatusMessage = "تم حفظ السؤال في قاعدة البيانات المشتركة — أصبح متاحاً فوراً في محاكي قياس.";
        DatabaseUpdated?.Invoke(this, EventArgs.Empty);

        int idx = Queue.IndexOf(SelectedItem);
        var next = Queue.Skip(idx + 1).FirstOrDefault(i => !i.IsApproved)
                   ?? Queue.FirstOrDefault(i => !i.IsApproved);
        if (next is not null) SelectedItem = next;
    }

    [RelayCommand]
    private async Task ApproveAllAsync()
    {
        int saved = 0;
        foreach (var item in Queue.Where(i => !i.IsApproved && !string.IsNullOrWhiteSpace(i.StemText)).ToList())
        {
            await SaveToSqliteAsync(item);
            saved++;
        }
        StatusMessage = ArabicDigits.Convert($"تم اعتماد وحفظ {saved} سؤال في قاعدة البيانات المشتركة.");
        if (saved > 0) DatabaseUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void DiscardSelected()
    {
        if (SelectedItem is null) return;
        int idx = Queue.IndexOf(SelectedItem);
        Queue.Remove(SelectedItem);
        SelectedItem = Queue.Count > 0 ? Queue[Math.Clamp(idx, 0, Queue.Count - 1)] : null;
    }

    private async Task SaveToSqliteAsync(StudioVerificationItem item)
    {
        if (item.IsApproved) return;

        long? stimulusId = null;
        if (!string.IsNullOrWhiteSpace(item.StimulusText))
        {
            stimulusId = await _questionRepo.SaveStimulusAsync(new Stimulus
            {
                Type = StimulusType.ReadingPassage,
                Title = $"نص — {item.SourceName}",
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

        var q = new Question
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
            SourcePdfName = item.SourceName,
            CreatedAt = DateTime.UtcNow,
            Options =
            [
                new QuestionOption { Label = "أ", OptionOrder = 1, OptionText = item.OptionA.Trim() },
                new QuestionOption { Label = "ب", OptionOrder = 2, OptionText = item.OptionB.Trim() },
                new QuestionOption { Label = "ج", OptionOrder = 3, OptionText = item.OptionC.Trim() },
                new QuestionOption { Label = "د", OptionOrder = 4, OptionText = item.OptionD.Trim() }
            ]
        };

        await _questionRepo.SaveQuestionAsync(q);
        item.IsApproved = true;
        item.NeedsManualAttention = false;
    }
}
