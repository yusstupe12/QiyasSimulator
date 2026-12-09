using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.App.ViewModels;

public sealed partial class ChoiceItemViewModel : ObservableObject
{
    public long OptionId { get; init; }
    public string Label { get; init; } = string.Empty;
    public string OptionText { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isSelected;
}

public sealed class ReviewGridItemViewModel
{
    public int QuestionOrder { get; init; }
    public string DisplayTitle => $"سؤال {ArabicDigits.Format(QuestionOrder)}";
    public bool IsIncomplete { get; init; }
    public bool IsFlagged { get; init; }
}

public sealed partial class SurveyChoiceViewModel : ObservableObject
{
    public int Rating { get; init; }
    public string Label { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class ExamKioskViewModel : ObservableObject, IDisposable
{
    private readonly ExamStateMachine _stateMachine;
    private readonly IAudioPlaybackService _audioService;
    private readonly IDataPathProvider _paths;
    private readonly DispatcherTimer _mainTimer;
    private readonly DispatcherTimer _preReadTimer;

    private DateTime _lastTickUtc;
    private long? _activeListeningStimulusId;
    private int _preReadRemainingSeconds;
    private bool _isTickBusy;
    private bool _isProctorExitConfirmation;
    private long? _lastRenderedQuestionId;
    private int _lastRenderedSectionOrder = -1;
    private SectionSubState _lastRenderedSubState = SectionSubState.ActiveQuestion;

    public ExamKioskViewModel(
        ExamStateMachine stateMachine,
        IAudioPlaybackService audioService,
        IDataPathProvider paths)
    {
        _stateMachine = stateMachine;
        _audioService = audioService;
        _paths = paths;

        _stateMachine.StateChanged += OnStateMachineChanged;
        _audioService.ProgressChanged += OnAudioProgressChanged;
        _audioService.PlaybackCompleted += OnAudioPlaybackCompleted;

        _mainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _mainTimer.Tick += OnMainTimerTick;

        _preReadTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _preReadTimer.Tick += OnPreReadTimerTick;

        FontSizeOptions = ["خط عادي", "خط كبير"];
        SelectedFontSizeOption = "خط عادي";
        WorkspaceFontSize = 16.0;
    }

    public ObservableCollection<ChoiceItemViewModel> CurrentChoices { get; } = new();
    public ObservableCollection<ReviewGridItemViewModel> ReviewGridItems { get; } = new();
    public ObservableCollection<SurveyChoiceViewModel> SurveyChoices { get; } = new();
    public List<string> FontSizeOptions { get; }

    public event EventHandler? QuestionViewReloaded;
    public event EventHandler<ExamDiagnosticReport?>? RequestExitExamView;

    // --- Header & Shell Properties (100% Eastern Arabic digits) ---
    [ObservableProperty] private string _headerTitleText = string.Empty;
    [ObservableProperty] private string _remainingTimeDisplay = "١٠:٠٠";
    [ObservableProperty] private Brush _timerTextBrush = Brushes.White;
    [ObservableProperty] private string _questionProgressDisplay = string.Empty;
    [ObservableProperty] private bool _showTimerAndProgress = true;
    [ObservableProperty] private bool _showProgressLine;

    // --- Utility Bar Properties ---
    [ObservableProperty] private bool _showUtilityBar;
    [ObservableProperty] private bool _showFormulasButton;
    [ObservableProperty] private bool _showFlagButton;
    [ObservableProperty] private bool _isCurrentQuestionFlagged;
    [ObservableProperty] private bool _showScratchpadButton;
    [ObservableProperty] private string _selectedFontSizeOption = "خط عادي";
    [ObservableProperty] private double _workspaceFontSize = 16.0;

    // --- In-Window Overlay States (Zero Secondary Topmost Windows!) ---
    [ObservableProperty] private bool _isFormulasOpen;
    [ObservableProperty] private bool _isScratchpadOpen;
    [ObservableProperty] private bool _isConfirmModalOpen;
    [ObservableProperty] private string _confirmModalTitle = "تأكيد إنهاء المراجعة";
    [ObservableProperty] private string _confirmModalMessage = string.Empty;

    // --- Phase Visibility Flags ---
    [ObservableProperty] private bool _isWelcomePhase;
    [ObservableProperty] private bool _isMetadataPhase;
    [ObservableProperty] private bool _isActiveQuestionPhase;
    [ObservableProperty] private bool _isSectionReviewPhase;
    [ObservableProperty] private bool _isSurveyPhase;
    [ObservableProperty] private bool _isTerminationPhase;

    // --- Welcome & Metadata Exact Qiyas Lines ---
    [ObservableProperty] private string _examBlueprintTitle = string.Empty;
    [ObservableProperty] private string _examineeWelcomeLine = string.Empty;
    [ObservableProperty] private string _metadataLine1 = string.Empty;
    [ObservableProperty] private string _metadataLine2 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlayAudioCheck))]
    private bool _isTestAudioPlaying;

    public bool CanPlayAudioCheck => !IsTestAudioPlaying;

    // --- Active Question Properties ---
    [ObservableProperty] private string _sectionTitleBanner = string.Empty;
    [ObservableProperty] private string _instructionHeader = string.Empty;
    [ObservableProperty] private string _instructionText = string.Empty;
    [ObservableProperty] private string _stimulusTitle = string.Empty;
    [ObservableProperty] private string _stimulusPassage = string.Empty;
    [ObservableProperty] private string _questionStem = string.Empty;
    [ObservableProperty] private string? _questionDiagramFullPath;

    // --- Navigation & Scroll-Gating Properties ---
    [ObservableProperty] private bool _isScrollGateActive;
    [ObservableProperty] private bool _showPreviousButton;
    [ObservableProperty] private bool _canNavigatePrevious;
    [ObservableProperty] private bool _canNavigateNext = true;
    [ObservableProperty] private string _nextButtonLabel = "التالي";

    // --- Listening Section Properties ---
    [ObservableProperty] private bool _isListeningItem;
    [ObservableProperty] private string _listeningStatusText = string.Empty;
    [ObservableProperty] private bool _isListeningAudioPlaying;
    [ObservableProperty] private double _listeningProgressPercent;

    // --- Section Review Properties ---
    [ObservableProperty] private string _reviewStatusNotice = string.Empty;

    // --- Survey Properties ---
    [ObservableProperty] private string _surveyStatement = string.Empty;
    [ObservableProperty] private bool _canSkipSurvey;

    partial void OnSelectedFontSizeOptionChanged(string value)
    {
        WorkspaceFontSize = value == "خط كبير" ? 22.0 : 16.0;
        QuestionViewReloaded?.Invoke(this, EventArgs.Empty);
    }

    public async Task InitializeAndStartAsync(ExamStartOptions options)
    {
        await _stateMachine.StartSessionAsync(options);
        _lastTickUtc = DateTime.UtcNow;
        _mainTimer.Start();
        SyncAllFromStateMachine(forceQuestionReload: true);
    }

    private async void OnMainTimerTick(object? sender, EventArgs e)
    {
        if (_isTickBusy) return;
        _isTickBusy = true;
        try
        {
            var now = DateTime.UtcNow;
            var delta = now - _lastTickUtc;
            _lastTickUtc = now;
            if (delta.TotalSeconds > 3) delta = TimeSpan.FromMilliseconds(500);
            await _stateMachine.TickAsync(delta);
        }
        finally
        {
            _isTickBusy = false;
        }
    }

    private void OnStateMachineChanged(object? sender, EventArgs e)
    {
        SyncAllFromStateMachine(forceQuestionReload: false);
    }

    private void SyncAllFromStateMachine(bool forceQuestionReload)
    {
        var session = _stateMachine.Session;
        var bp = _stateMachine.Blueprint;
        if (session is null || bp is null) return;

        HeaderTitleText = ArabicDigits.Convert($"{bp.Name} - {session.ExamineeName}");
        ExamBlueprintTitle = ArabicDigits.Convert(bp.Name);
        ExamineeWelcomeLine = $"مرحباً بك \"{session.ExamineeName}\"";

        var phase = _stateMachine.CurrentPhase;
        var subState = _stateMachine.SectionSubState;

        IsWelcomePhase = phase == ExamPhase.WelcomeAudioCheck;
        IsMetadataPhase = phase == ExamPhase.MetadataVerification;
        IsActiveQuestionPhase = phase == ExamPhase.InSection && subState == SectionSubState.ActiveQuestion;
        IsSectionReviewPhase = phase == ExamPhase.InSection && subState == SectionSubState.SectionReview;
        IsSurveyPhase = phase == ExamPhase.PostExamSurvey;
        IsTerminationPhase = phase == ExamPhase.ExamTermination;
        ShowTimerAndProgress = phase is not ExamPhase.ExamTermination and not ExamPhase.Completed;

        // Live countdown timer strictly in Eastern Arabic digits (٠-٩)
        TimeSpan remaining = phase == ExamPhase.InSection
            ? (_stateMachine.CurrentSection?.RemainingTime ?? TimeSpan.Zero)
            : _stateMachine.PhaseRemainingTime;

        RemainingTimeDisplay = ArabicDigits.FormatTimer(remaining);
        if (remaining <= TimeSpan.FromMinutes(1) && remaining > TimeSpan.Zero)
            TimerTextBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0xCC));
        else if (remaining <= TimeSpan.FromMinutes(2) && remaining > TimeSpan.Zero)
            TimerTextBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xEC, 0x99));
        else
            TimerTextBrush = Brushes.White;

        // Utility toolbar (visible during active exam sections)
        ShowUtilityBar = phase == ExamPhase.InSection;
        ShowFormulasButton = IsActiveQuestionPhase && (_stateMachine.CurrentSection?.Section.AllowFormulas == true);
        ShowFlagButton = IsActiveQuestionPhase;
        ShowScratchpadButton = !_stateMachine.IsStrictMode && phase == ExamPhase.InSection;

        if (!ShowFormulasButton) IsFormulasOpen = false;
        if (!ShowScratchpadButton) IsScratchpadOpen = false;

        // Exact Qiyas Metadata screen lines in proper Arabic grammar & Eastern Arabic digits
        int totalSectionQ = _stateMachine.Sections.Sum(s => s.IsLoaded ? s.Questions.Count : s.Section.QuestionCount);
        int sectionCount = _stateMachine.Sections.Count;
        int examMinutes = _stateMachine.Sections.Sum(s => Math.Max(1, (int)Math.Round(s.RemainingTime.TotalMinutes)));
        int avgMinutesPerSec = sectionCount > 0 ? (int)Math.Round((double)examMinutes / sectionCount) : 25;
        int totalDuration = bp.TutorialMinutes + examMinutes + bp.SurveyMinutes;

        string sectionsPhrase = sectionCount switch
        {
            1 => $"في قسم واحد مخصص له {FormatArabicMinutes(avgMinutesPerSec)}",
            2 => $"مقسمة على قسمين مخصص لكل منهما {FormatArabicMinutes(avgMinutesPerSec)}",
            _ => $"مقسمة على {FormatArabicSections(sectionCount)} مخصص لكل منها {FormatArabicMinutes(avgMinutesPerSec)}"
        };
        MetadataLine1 = ArabicDigits.Convert(
            $"يتضمن هذا الاختبار {FormatArabicQuestions(totalSectionQ)}، {sectionsPhrase}.");

        string tutorialPhrase = bp.TutorialMinutes == 10
            ? "عشر (١٠) دقائق للتعليمات"
            : $"{FormatArabicMinutes(bp.TutorialMinutes)} للتعليمات";
        string surveyClause = bp.SurveyMinutes > 0
            ? $" و {FormatArabicMinutes(bp.SurveyMinutes)} للاستبيان"
            : string.Empty;
        MetadataLine2 = ArabicDigits.Convert(
            $"لديك {FormatArabicMinutes(totalDuration)} لإتمام هذا الاختبار، وتشمل {tutorialPhrase} و {FormatArabicMinutes(examMinutes)} للاختبار{surveyClause}.");

        if (IsWelcomePhase)
        {
            ShowProgressLine = false;
            ShowPreviousButton = false;
            CanNavigatePrevious = false;
            CanNavigateNext = true;
            NextButtonLabel = "التالي";
            IsScrollGateActive = false;
        }
        else if (IsMetadataPhase)
        {
            ShowProgressLine = false;
            ShowPreviousButton = true;
            CanNavigatePrevious = true;
            CanNavigateNext = true;
            NextButtonLabel = "التالي";
            IsScrollGateActive = false;
        }
        else if (IsActiveQuestionPhase && _stateMachine.CurrentSection is not null && _stateMachine.CurrentQuestion is not null)
        {
            var sec = _stateMachine.CurrentSection;
            var qState = _stateMachine.CurrentQuestion;
            var q = qState.Question;

            ShowProgressLine = true;
            QuestionProgressDisplay = ArabicDigits.Convert($"{qState.QuestionOrder} من {sec.TotalQuestions}");
            SectionTitleBanner = ArabicDigits.Convert(sec.Section.Title);
            IsCurrentQuestionFlagged = qState.IsFlagged;
            ShowPreviousButton = true;
            CanNavigatePrevious = _stateMachine.CanGoPrevious;
            NextButtonLabel = "التالي";

            bool questionChanged = forceQuestionReload ||
                                   _lastRenderedQuestionId != q.Id ||
                                   _lastRenderedSectionOrder != sec.Section.SectionOrder ||
                                   _lastRenderedSubState != SectionSubState.ActiveQuestion;

            if (questionChanged)
            {
                _lastRenderedQuestionId = q.Id;
                _lastRenderedSectionOrder = sec.Section.SectionOrder;
                _lastRenderedSubState = SectionSubState.ActiveQuestion;

                InstructionHeader = ArabicDigits.Convert(q.InstructionHeader);
                InstructionText = ArabicDigits.Convert(q.InstructionText);
                StimulusTitle = ArabicDigits.Convert(q.Stimulus?.Title ?? string.Empty);
                StimulusPassage = ArabicDigits.Convert(q.Stimulus?.ContentArabic ?? string.Empty);
                QuestionStem = q.StemText;
                QuestionDiagramFullPath = string.IsNullOrWhiteSpace(q.DiagramPath)
                    ? null
                    : _paths.ResolveAssetFullPath(q.DiagramPath);

                CurrentChoices.Clear();
                foreach (var opt in q.Options.OrderBy(o => o.OptionOrder))
                {
                    CurrentChoices.Add(new ChoiceItemViewModel
                    {
                        OptionId = opt.Id,
                        Label = opt.Label,
                        OptionText = opt.OptionText,
                        IsSelected = qState.SelectedOptionId == opt.Id
                    });
                }

                ConfigureListeningForQuestion(sec, qState);
                QuestionViewReloaded?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                foreach (var c in CurrentChoices)
                    c.IsSelected = qState.SelectedOptionId == c.OptionId;
            }

            CanNavigateNext = !IsScrollGateActive;
        }
        else if (IsSectionReviewPhase && _stateMachine.CurrentSection is not null)
        {
            var sec = _stateMachine.CurrentSection;
            StopListeningTimersAndAudio();
            _lastRenderedSubState = SectionSubState.SectionReview;

            ShowProgressLine = false;
            SectionTitleBanner = ArabicDigits.Convert(sec.Section.Title);
            IsScrollGateActive = false;

            ReviewGridItems.Clear();
            foreach (var item in sec.Questions.OrderBy(q => q.QuestionOrder))
            {
                ReviewGridItems.Add(new ReviewGridItemViewModel
                {
                    QuestionOrder = item.QuestionOrder,
                    IsIncomplete = item.IsIncomplete,
                    IsFlagged = item.IsFlagged
                });
            }
        }
        else if (IsSurveyPhase)
        {
            StopListeningTimersAndAudio();
            int idx = _stateMachine.CurrentSurveyIndex;
            var sItem = _stateMachine.SurveyItems[idx];

            ShowProgressLine = true;
            QuestionProgressDisplay = ArabicDigits.Convert($"{idx + 1} من {_stateMachine.SurveyItems.Count}");
            SurveyStatement = sItem.Statement;
            CanSkipSurvey = !_stateMachine.IsStrictMode;
            ShowPreviousButton = true;
            CanNavigatePrevious = idx > 0;
            CanNavigateNext = true;
            NextButtonLabel = "التالي";
            IsScrollGateActive = false;

            SurveyChoices.Clear();
            for (int r = 1; r <= SurveyItem.ArabicLikertLabels.Length; r++)
            {
                SurveyChoices.Add(new SurveyChoiceViewModel
                {
                    Rating = r,
                    Label = SurveyItem.ArabicLikertLabels[r - 1],
                    IsSelected = sItem.SelectedRating == r
                });
            }
        }
        else if (IsTerminationPhase)
        {
            StopListeningTimersAndAudio();
            ShowProgressLine = false;
            IsScrollGateActive = false;
            IsFormulasOpen = false;
            IsScratchpadOpen = false;
        }
    }

    private void ConfigureListeningForQuestion(RuntimeSectionState sec, RuntimeQuestionState qState)
    {
        bool isListening = sec.Section.SectionType == SectionType.Listening &&
                           qState.Question.Stimulus?.Type == StimulusType.AudioClip;
        IsListeningItem = isListening;

        if (!isListening)
        {
            StopListeningTimersAndAudio();
            return;
        }

        var stim = qState.Question.Stimulus!;
        if (_stateMachine.HasStimulusAudioPlayed(stim.Id))
        {
            if (_activeListeningStimulusId != stim.Id || !_audioService.IsPlaying)
            {
                _preReadTimer.Stop();
                IsListeningAudioPlaying = false;
                ListeningProgressPercent = 100;
                ListeningStatusText = "تم تشغيل المقطع الصوتي بالكامل.";
            }
            return;
        }

        if (_activeListeningStimulusId == stim.Id && (_preReadTimer.IsEnabled || _audioService.IsPlaying))
            return;

        StopListeningTimersAndAudio();
        _activeListeningStimulusId = stim.Id;
        _preReadRemainingSeconds = Math.Max(3, stim.PreReadSeconds);
        ListeningProgressPercent = 0;
        IsListeningAudioPlaying = false;
        ListeningStatusText = ArabicDigits.Convert($"لديك {FormatArabicSeconds(_preReadRemainingSeconds)} لقراءة السؤال قبل بدء المقطع الصوتي");
        _preReadTimer.Start();
    }

    private void OnPreReadTimerTick(object? sender, EventArgs e)
    {
        _preReadRemainingSeconds--;
        if (_preReadRemainingSeconds > 0)
        {
            ListeningStatusText = ArabicDigits.Convert($"لديك {FormatArabicSeconds(_preReadRemainingSeconds)} لقراءة السؤال قبل بدء المقطع الصوتي");
            return;
        }

        _preReadTimer.Stop();
        var stim = _stateMachine.CurrentQuestion?.Question.Stimulus;
        if (stim is null || string.IsNullOrWhiteSpace(stim.MediaPath))
        {
            ListeningStatusText = "تعذّر العثور على الملف الصوتي.";
            return;
        }

        string fullPath = _paths.ResolveAssetFullPath(stim.MediaPath);
        _stateMachine.MarkStimulusAudioPlayed(stim.Id);
        IsListeningAudioPlaying = true;
        ListeningProgressPercent = 0;
        ListeningStatusText = "جارٍ التشغيل...";
        _audioService.PlaySingleShot(fullPath);
    }

    private void OnAudioProgressChanged(object? sender, double progress)
    {
        if (IsListeningItem && IsListeningAudioPlaying)
            ListeningProgressPercent = Math.Round(progress * 100.0, 1);
    }

    private void OnAudioPlaybackCompleted(object? sender, EventArgs e)
    {
        if (IsTestAudioPlaying)
            IsTestAudioPlaying = false;

        if (IsListeningItem && IsListeningAudioPlaying)
        {
            IsListeningAudioPlaying = false;
            ListeningProgressPercent = 100;
            ListeningStatusText = "انتهى تشغيل المقطع الصوتي.";
        }
    }

    private void StopListeningTimersAndAudio()
    {
        _preReadTimer.Stop();
        if (IsListeningAudioPlaying || IsTestAudioPlaying)
        {
            _audioService.Stop();
            IsListeningAudioPlaying = false;
            IsTestAudioPlaying = false;
        }
        _activeListeningStimulusId = null;
    }

    public void UpdateScrollGateStatus(bool hasOverflow, bool allOverflowPanesAtBottom)
    {
        if (!IsActiveQuestionPhase || _stateMachine.CurrentQuestion is null)
        {
            IsScrollGateActive = false;
            CanNavigateNext = true;
            return;
        }

        if (!hasOverflow || allOverflowPanesAtBottom)
            _stateMachine.MarkCurrentScrolledToBottom();

        IsScrollGateActive = hasOverflow && !_stateMachine.CurrentQuestion.HasScrolledToBottom;
        CanNavigateNext = !IsScrollGateActive;
    }

    // --- Commands ---

    [RelayCommand]
    private void PlayAudioCheckTest()
    {
        string testPath = _paths.ResolveAssetFullPath(@"Data\Assets\Audio\audio_check_test.wav");
        IsTestAudioPlaying = true;
        _audioService.PlayTestClip(testPath);
    }

    [RelayCommand]
    private void SelectChoice(long optionId) => _stateMachine.SelectOption(optionId);

    [RelayCommand]
    private void ToggleFlag() => _stateMachine.ToggleFlag();

    [RelayCommand]
    private void ToggleFormulas() => IsFormulasOpen = !IsFormulasOpen;

    [RelayCommand]
    private void CloseFormulas() => IsFormulasOpen = false;

    [RelayCommand]
    private void ToggleScratchpad()
    {
        if (!_stateMachine.IsStrictMode)
            IsScratchpadOpen = !IsScratchpadOpen;
    }

    [RelayCommand]
    private void CloseScratchpad() => IsScratchpadOpen = false;

    [RelayCommand]
    private async Task NavigatePreviousAsync()
    {
        if (IsMetadataPhase)
            await _stateMachine.ReturnToWelcomeFromMetadataAsync();
        else if (IsSurveyPhase)
            _stateMachine.SurveyPrevious();
        else if (IsActiveQuestionPhase)
            _stateMachine.NavigatePrevious();
    }

    [RelayCommand]
    private async Task NavigateNextAsync()
    {
        if (IsWelcomePhase)
        {
            _audioService.Stop();
            IsTestAudioPlaying = false;
            await _stateMachine.AdvanceFromWelcomeAsync();
        }
        else if (IsMetadataPhase)
        {
            await _stateMachine.AdvanceFromMetadataAsync();
        }
        else if (IsActiveQuestionPhase)
        {
            if (IsScrollGateActive) return;
            await _stateMachine.NavigateNextAsync();
        }
        else if (IsSurveyPhase)
        {
            await _stateMachine.SurveyNextAsync();
        }
    }

    [RelayCommand]
    private void JumpToReviewQuestion(int questionOrder)
    {
        ReviewStatusNotice = string.Empty;
        _stateMachine.JumpToQuestionFromReview(questionOrder);
    }

    [RelayCommand]
    private void ReviewAll()
    {
        ReviewStatusNotice = string.Empty;
        _stateMachine.StartFilteredReview(ReviewFilterMode.ReviewAll);
    }

    [RelayCommand]
    private void ReviewIncomplete()
    {
        if (!_stateMachine.StartFilteredReview(ReviewFilterMode.ReviewIncomplete))
            ReviewStatusNotice = "لا توجد أسئلة غير مكتملة في هذا القسم.";
        else
            ReviewStatusNotice = string.Empty;
    }

    [RelayCommand]
    private void ReviewFlagged()
    {
        if (!_stateMachine.StartFilteredReview(ReviewFilterMode.ReviewFlagged))
            ReviewStatusNotice = "لا توجد أسئلة مميزة بعلامة في هذا القسم.";
        else
            ReviewStatusNotice = string.Empty;
    }

    [RelayCommand]
    private void RequestEndReview()
    {
        _isProctorExitConfirmation = false;
        ConfirmModalTitle = "تأكيد إنهاء المراجعة";
        ConfirmModalMessage = "أنت على وشك إنهاء هذا القسم، وعند إنهاء هذا القسم لن تستطيع العودة إليه مرة أخرى. هل أنت متأكد من رغبتك في إنهاء المراجعة؟";
        IsConfirmModalOpen = true;
    }

    public void RequestEarlyExitConfirmation()
    {
        _isProctorExitConfirmation = true;
        ConfirmModalTitle = "تأكيد إنهاء الجلسة";
        ConfirmModalMessage = "هل أنت متأكد من رغبتك في الخروج من الاختبار الآن والعودة إلى الشاشة الرئيسية؟";
        IsConfirmModalOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmModalYesAsync()
    {
        IsConfirmModalOpen = false;
        IsFormulasOpen = false;
        IsScratchpadOpen = false;

        if (_isProctorExitConfirmation)
        {
            _mainTimer.Stop();
            StopListeningTimersAndAudio();
            RequestExitExamView?.Invoke(this, null);
            return;
        }

        ReviewStatusNotice = string.Empty;
        await _stateMachine.LockCurrentSectionAndAdvanceAsync();
    }

    [RelayCommand]
    private void ConfirmModalNo()
    {
        IsConfirmModalOpen = false;
    }

    [RelayCommand]
    private void SelectSurveyRating(int rating) => _stateMachine.SelectSurveyRating(rating);

    [RelayCommand]
    private async Task SkipSurveyAsync() => await _stateMachine.SkipSurveyAsync();

    [RelayCommand]
    private async Task FinalizeAndExitExamAsync()
    {
        _mainTimer.Stop();
        StopListeningTimersAndAudio();
        var report = await _stateMachine.FinalizeExamAsync();
        RequestExitExamView?.Invoke(this, report);
    }

    private static string FormatArabicMinutes(int count) => count switch
    {
        1 => "دقيقة واحدة",
        2 => "دقيقتين",
        >= 3 and <= 10 => $"{count} دقائق",
        _ => $"{count} دقيقة"
    };

    private static string FormatArabicSeconds(int count) => count switch
    {
        1 => "ثانية واحدة",
        2 => "ثانيتين",
        >= 3 and <= 10 => $"{count} ثوانٍ",
        _ => $"{count} ثانية"
    };

    private static string FormatArabicQuestions(int count) => count switch
    {
        1 => "سؤال واحد",
        2 => "سؤالين",
        >= 3 and <= 10 => $"{count} أسئلة",
        _ => $"{count} سؤالاً"
    };

    private static string FormatArabicSections(int count) => count switch
    {
        1 => "قسم واحد",
        2 => "قسمين",
        >= 3 and <= 10 => $"{count} أقسام",
        _ => $"{count} قسماً"
    };

    public void Dispose()
    {
        _mainTimer.Stop();
        _preReadTimer.Stop();
        _audioService.Stop();
        _stateMachine.StateChanged -= OnStateMachineChanged;
        _audioService.ProgressChanged -= OnAudioProgressChanged;
        _audioService.PlaybackCompleted -= OnAudioPlaybackCompleted;
    }
}
