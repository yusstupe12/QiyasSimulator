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
    [ObservableProperty] private string _subSkill = "حساب";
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
    private readonly PythonVisionClient _visionClient;
    private readonly DiagramCropper _diagramCropper;
    private readonly IQuestionBankRepository _questionRepo;
    private readonly IDataPathProvider _paths;

    private CancellationTokenSource? _cts;
    private TaskCompletionSource<bool>? _pauseTcs;
    private readonly StringBuilder _logBuilder = new();
    private readonly object _logLock = new();

    public SourcingViewModel(
        PdfPageRasterizer rasterizer,
        PythonVisionClient visionClient,
        DiagramCropper diagramCropper,
        IQuestionBankRepository questionRepo,
        IDataPathProvider paths)
    {
        _rasterizer = rasterizer;
        _visionClient = visionClient;
        _diagramCropper = diagramCropper;
        _questionRepo = questionRepo;
        _paths = paths;

        _visionClient.LogLineEmitted += (_, line) => AppendLog(line);

        PythonExePath = _visionClient.PythonExecutablePath;
        VisionScriptPath = _visionClient.ScriptPath;

        LayoutModeOptions = VlmSettings.LayoutModeOptions.ToList();
        SelectedLayoutMode = LayoutModeOptions[0]; // AutoSmartCrop (default)
        DomainOptions = ["كمي", "لفظي", "استماع"];
    }

    public ObservableCollection<StudioVerificationItem> Queue { get; } = new();
    public List<LayoutModeOption> LayoutModeOptions { get; }
    public List<string> DomainOptions { get; }

    public event EventHandler? DatabaseUpdated;

    // --- Dedicated Python Vision Engine State ---
    [ObservableProperty] private string _visionStatusBadge = "جارٍ الفحص...";
    [ObservableProperty] private string _visionSummaryText = "محرك رؤية مخصص لمقارنة البكسلات والقوالب الرياضية (Pixel-to-ASCII) مع قراءة العربية محلياً بدون نماذج AI ثقيلة.";
    [ObservableProperty] private bool _isCheckingEngine;
    [ObservableProperty] private bool _isEngineReady;
    [ObservableProperty] private string _pythonExePath = string.Empty;
    [ObservableProperty] private string _visionScriptPath = string.Empty;
    [ObservableProperty] private bool _cleanFaintWatermarks = true;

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

    // --- Execution State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartExtraction))]
    private bool _isRunning;

    public bool CanStartExtraction => !IsRunning && (IsPdfSource ? File.Exists(SelectedPdfPath) : SelectedImageFiles.Count > 0);

    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax = 100;
    [ObservableProperty] private string _statusMessage = "اختر ملف PDF أو صوراً ثم اضغط «بدء الاستخراج» — يعمل محرك الرؤية Python فوراً على المعالج.";
    [ObservableProperty] private string _extractionLog = string.Empty;
    [ObservableProperty] private StudioVerificationItem? _selectedItem;

    public string PauseButtonLabel => IsPaused ? "استئناف" : "إيقاف مؤقت";

    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(PauseButtonLabel));
    partial void OnSelectedPdfPathChanged(string value) => OnPropertyChanged(nameof(CanStartExtraction));
    partial void OnSelectedImageFilesChanged(List<string> value) => OnPropertyChanged(nameof(CanStartExtraction));

    partial void OnPythonExePathChanged(string value)
    {
        _visionClient.PythonExecutablePath = value.Trim();
    }

    partial void OnVisionScriptPathChanged(string value)
    {
        _visionClient.ScriptPath = value.Trim();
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
    private async Task CheckVisionEngineAsync()
    {
        if (IsCheckingEngine) return;
        IsCheckingEngine = true;
        VisionStatusBadge = "جارٍ الفحص...";

        try
        {
            // Live re-discover embedded qiyas_vision.exe or newly created .venv WITHOUT restarting Studio!
            _visionClient.PythonExecutablePath = PythonExePath.Trim();
            _visionClient.ScriptPath = VisionScriptPath.Trim();
            _visionClient.RefreshDiscovery(forceRediscover: false);
            PythonExePath = _visionClient.PythonExecutablePath;
            VisionScriptPath = _visionClient.ScriptPath;

            var info = await _visionClient.CheckHealthAsync();
            IsEngineReady = info.Ok;

            if (info.Ok)
            {
                VisionStatusBadge = info.IsEmbeddedExecutable ? "مدمج وجاهز ✓" : "جاهز للعمل ✓";
                VisionSummaryText = ArabicDigits.Convert(
                    $"{info.ActiveModeArabic} — قوالب الشارات: {info.BadgeTemplates}، قوالب الأرقام والرياضيات: {info.MathTemplates}، OCR: {info.OcrLanguage}، تهيئة في {info.InitMs} مللي ثانية (خفيف ومناسب للأجهزة الاقتصادية بدون GPU).");
                AppendLog($"✓ فحص محرك الرؤية ناجح: {info.ActiveModeArabic} ({info.InitMs}ms).");
            }
            else
            {
                VisionStatusBadge = "غير جاهز ✕";
                VisionSummaryText = info.ErrorMessage;
                AppendLog($"⚠ تعذّر فحص محرك الرؤية: {info.ErrorMessage}");
            }
        }
        finally
        {
            IsCheckingEngine = false;
        }
    }

    [RelayCommand]
    private void BrowsePythonExe()
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختيار ملف python.exe",
            Filter = "Python Executable (python.exe)|python.exe|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
            PythonExePath = dlg.FileName;
    }

    [RelayCommand]
    private void BrowseVisionScript()
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختيار سكربت أداة الرؤية (qiyas_vision.py)",
            Filter = "Python Script (*.py)|*.py"
        };
        if (dlg.ShowDialog() == true)
            VisionScriptPath = dlg.FileName;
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
            EndPage = PdfTotalPages;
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
    private async Task StartExtractionAsync()
    {
        if (!CanStartExtraction) return;

        _visionClient.PythonExecutablePath = PythonExePath.Trim();
        _visionClient.ScriptPath = VisionScriptPath.Trim();
        _visionClient.RefreshDiscovery(forceRediscover: false);
        PythonExePath = _visionClient.PythonExecutablePath;
        VisionScriptPath = _visionClient.ScriptPath;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsRunning = true;
        IsPaused = false;
        ProgressValue = 0;

        try
        {
            string sourceLabel = string.IsNullOrWhiteSpace(CustomSourceTag)
                ? (IsPdfSource ? Path.GetFileName(SelectedPdfPath) : "مصدر صور")
                : CustomSourceTag.Trim();

            StatusMessage = "جارٍ تحويل الصفحات بدقة 300 DPI وتجهيز البطاقات...";
            AppendLog($"بدء الاستخراج بمحرك Python Vision (نمط={SelectedLayoutMode.DisplayNameArabic}، تنظيف العلامات المائية={CleanFaintWatermarks}).");

            int safeStart = Math.Max(1, StartPage);
            int safeEnd = PdfTotalPages > 0 ? Math.Clamp(EndPage, 1, PdfTotalPages) : Math.Max(safeStart, EndPage);
            if (safeStart > safeEnd) (safeStart, safeEnd) = (safeEnd, safeStart);
            StartPage = safeStart;
            EndPage = safeEnd;

            List<RasterizedTile> tiles = IsPdfSource
                ? await _rasterizer.RasterizePagesAsync(SelectedPdfPath, StartPage, EndPage, SelectedLayoutMode.Mode, 1280, cleanFaintWatermarks: false, ct)
                : await _rasterizer.PrepareImageFilesAsync(SelectedImageFiles, SelectedLayoutMode.Mode, 1280, cleanFaintWatermarks: false, ct);

            ProgressMax = Math.Max(1, tiles.Count);
            AppendLog($"تم تجهيز {tiles.Count} شريحة بدقة عالية — جارٍ التحليل البصري...");

            int processed = 0;
            int skippedNonQuestion = 0;
            int extractedCount = 0;
            string pendingTrailingPassage = string.Empty;

            foreach (var tile in tiles)
            {
                ct.ThrowIfCancellationRequested();

                if (_pauseTcs is not null)
                {
                    StatusMessage = $"متوقف مؤقتاً عند {tile.ColumnLabel}...";
                    await _pauseTcs.Task.WaitAsync(ct);
                }

                StatusMessage = ArabicDigits.Convert($"جارٍ التحليل البصري (Python Vision): {tile.ColumnLabel} ({processed + 1} من {tiles.Count})");
                var outcome = await _visionClient.ExtractTileAsync(tile, CleanFaintWatermarks, ct);

                if (outcome.Succeeded && outcome.ParsedResult is not null)
                {
                    string trailing = outcome.ParsedResult.TrailingStimulusText?.Trim() ?? string.Empty;
                    if (!outcome.ParsedResult.IsQuestionPage || outcome.ParsedResult.Questions.Count == 0)
                    {
                        if (!string.IsNullOrWhiteSpace(trailing))
                        {
                            // Passage-only page (e.g., long reading passage continuing on next page)
                            pendingTrailingPassage = string.IsNullOrWhiteSpace(pendingTrailingPassage)
                                ? trailing
                                : $"{pendingTrailingPassage}\n\n{trailing}";
                            AppendLog($"📄 {tile.ColumnLabel}: نص استيعاب مقروء سيجري ربطه تلقائياً بأسئلة الصفحة التالية.");
                        }
                        else
                        {
                            skippedNonQuestion++;
                            AppendLog($"↷ {tile.ColumnLabel}: صفحة غلاف أو نموذج إجابات بدون أسئلة — تم التخطي تلقائياً.");
                        }
                    }
                    else
                    {
                        bool consumedPending = false;
                        foreach (var dto in outcome.ParsedResult.Questions)
                        {
                            string qStim = !string.IsNullOrWhiteSpace(dto.StimulusText)
                                ? dto.StimulusText.Trim()
                                : (outcome.ParsedResult.StimulusText?.Trim() ?? string.Empty);

                            // Carry over cross-page reading passage (e.g., p229 "قطعة السراب" -> p230, p330 "1- يقتل الذباب" -> p331)
                            if (!string.IsNullOrWhiteSpace(pendingTrailingPassage) &&
                                string.Equals(dto.SubSkill, "استيعاب المقروء", StringComparison.OrdinalIgnoreCase))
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

                            var item = CreateVerificationItem(sourceLabel, tile, qStim, dto);
                            Queue.Add(item);
                            SelectedItem ??= item;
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
                    AppendLog($"⚠ {tile.ColumnLabel}: {outcome.ErrorMessage ?? "تعذّر التحليل البصري"} — أضيف للمراجعة اليدوية.");
                    var manual = new StudioVerificationItem
                    {
                        SourceName = sourceLabel,
                        PageNumber = tile.PageNumber,
                        ColumnLabel = tile.ColumnLabel,
                        MasterImagePath = tile.MasterImagePath,
                        NeedsManualAttention = true,
                        WarningMessage = outcome.ErrorMessage ?? "تعذّر الاستخراج البصري لهذه الشريحة — يمكنك الإدخال والقص يدوياً."
                    };
                    Queue.Add(manual);
                    SelectedItem ??= manual;
                }

                processed++;
                ProgressValue = processed;
            }

            string skipNote = skippedNonQuestion > 0 ? $" (تم تخطي {skippedNonQuestion} صفحة غلاف/بدون أسئلة)" : string.Empty;
            StatusMessage = ArabicDigits.Convert($"اكتمل الاستخراج البصري! {extractedCount} سؤال جاهز للمراجعة{skipNote}.");
            VisionStatusBadge = "جاهز للعمل ✓";
            IsEngineReady = true;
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
            // Release worker RAM immediately after batch completes (keeps memory minimal on budget 4 GB PCs)
            _visionClient.StopWorker();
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
            WarningMessage = keyUnknown ? "يرجى تحديد مفتاح الإجابة الصحيحة قبل الاعتماد (المصدر غير محلول)." : null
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

    private readonly Dictionary<string, long> _savedStimulusCache = new(StringComparer.Ordinal);

    private async Task SaveToSqliteAsync(StudioVerificationItem item)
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
                    Title = $"نص — {item.SourceName}",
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
            Options = options
        };

        await _questionRepo.SaveQuestionAsync(q);
        item.IsApproved = true;
        item.NeedsManualAttention = false;
    }
}
