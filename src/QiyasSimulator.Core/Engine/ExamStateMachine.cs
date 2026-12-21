using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Core.Engine;

public sealed class ExamStartOptions
{
    public required ExamBlueprint Blueprint { get; init; }
    public required string ExamineeName { get; init; }
    public ExamMode Mode { get; init; } = ExamMode.StrictHallSimulation;
    public ExamDomainFocus DomainFocus { get; init; } = ExamDomainFocus.All;
    public string? SourceFilter { get; init; }
    public bool SkipTutorial { get; init; }
    public bool SkipSurvey { get; init; }
    public int? CustomMinutesPerSection { get; init; }
    public int? CustomQuestionsPerSection { get; init; }
}

public sealed class ExamStateMachine
{
    private readonly ExamAssembler _assembler;
    private readonly MstRouter _mstRouter;
    private readonly IExamSessionRepository _sessionRepository;
    private readonly TelemetryCalculator _telemetryCalculator;

    private readonly HashSet<long> _usedQuestionIds = new();
    private readonly List<RuntimeSectionState> _sections = new();
    private List<int> _navigationQueue = new(); // 0-based indices into CurrentSection.Questions
    private int _queuePosition;
    private bool _skipSurvey;
    private int? _customMinutesPerSection;
    private int? _customQuestionsPerSection;
    private string? _sourceFilter;
    private MstPerformanceBand? _nextMstBand;

    public ExamStateMachine(
        ExamAssembler assembler,
        MstRouter mstRouter,
        IExamSessionRepository sessionRepository,
        TelemetryCalculator telemetryCalculator)
    {
        _assembler = assembler;
        _mstRouter = mstRouter;
        _sessionRepository = sessionRepository;
        _telemetryCalculator = telemetryCalculator;
    }

    public ExamSession? Session { get; private set; }
    public ExamBlueprint? Blueprint { get; private set; }
    public ExamPhase CurrentPhase { get; private set; } = ExamPhase.Hub;
    public SectionSubState SectionSubState { get; private set; } = SectionSubState.ActiveQuestion;
    public ReviewFilterMode ActiveReviewFilter { get; private set; } = ReviewFilterMode.None;
    public IReadOnlyList<RuntimeSectionState> Sections => _sections;

    public int CurrentSectionIndex { get; private set; } = -1;
    public RuntimeSectionState? CurrentSection =>
        CurrentSectionIndex >= 0 && CurrentSectionIndex < _sections.Count ? _sections[CurrentSectionIndex] : null;

    public RuntimeQuestionState? CurrentQuestion
    {
        get
        {
            if (CurrentSection is null || SectionSubState != SectionSubState.ActiveQuestion)
                return null;
            if (_queuePosition < 0 || _queuePosition >= _navigationQueue.Count)
                return null;
            int qIndex = _navigationQueue[_queuePosition];
            return qIndex >= 0 && qIndex < CurrentSection.Questions.Count ? CurrentSection.Questions[qIndex] : null;
        }
    }

    public TimeSpan PhaseRemainingTime { get; private set; }
    public List<SurveyItem> SurveyItems { get; private set; } = SurveyItem.CreateDefaultQiyasSurvey();
    public int CurrentSurveyIndex { get; private set; }
    public ExamDiagnosticReport? FinalReport { get; private set; }

    public bool IsStrictMode => Session?.Mode == ExamMode.StrictHallSimulation;
    public bool CanGoPrevious =>
        CurrentPhase == ExamPhase.InSection &&
        SectionSubState == SectionSubState.ActiveQuestion &&
        _queuePosition > 0;

    public bool IsInFilteredReview => ActiveReviewFilter != ReviewFilterMode.None;

    public event EventHandler? StateChanged;
    public event EventHandler<RuntimeSectionState>? SectionLocked;

    public async Task StartSessionAsync(ExamStartOptions options, CancellationToken ct = default)
    {
        Blueprint = options.Blueprint;
        _usedQuestionIds.Clear();
        _sections.Clear();
        _navigationQueue.Clear();
        _queuePosition = 0;
        _nextMstBand = null;
        FinalReport = null;
        SurveyItems = SurveyItem.CreateDefaultQiyasSurvey();
        CurrentSurveyIndex = 0;

        bool allowSkips = options.Mode == ExamMode.GuidedPractice;
        _skipSurvey = allowSkips && options.SkipSurvey;
        _customMinutesPerSection = options.CustomMinutesPerSection;
        _customQuestionsPerSection = options.CustomQuestionsPerSection;
        _sourceFilter = string.IsNullOrWhiteSpace(options.SourceFilter) ? null : options.SourceFilter.Trim();

        var orderedSections = options.Blueprint.Sections.OrderBy(s => s.SectionOrder).ToList();
        var effectiveSections = BuildEffectiveSections(orderedSections, options.DomainFocus);

        foreach (var sec in effectiveSections)
        {
            int mins = _customMinutesPerSection ?? sec.DurationMinutes;
            _sections.Add(new RuntimeSectionState
            {
                Section = sec,
                RemainingTime = TimeSpan.FromMinutes(Math.Max(1, mins)),
                IsLocked = false,
                IsLoaded = false
            });
        }

        string focusSuffix = options.DomainFocus switch
        {
            ExamDomainFocus.VerbalOnly => " (لفظي فقط)",
            ExamDomainFocus.QuantitativeOnly => " (كمي فقط)",
            _ => string.Empty
        };

        bool skipTutorial = allowSkips && options.SkipTutorial;
        ExamPhase initialPhase = skipTutorial ? ExamPhase.InSection : ExamPhase.WelcomeAudioCheck;

        Session = new ExamSession
        {
            BlueprintId = options.Blueprint.Id,
            BlueprintName = $"{options.Blueprint.Name}{focusSuffix}",
            ExamineeName = string.IsNullOrWhiteSpace(options.ExamineeName) ? "المختبر" : options.ExamineeName.Trim(),
            Mode = options.Mode,
            StartedAt = DateTime.UtcNow,
            CurrentPhase = initialPhase,
            CurrentSectionOrder = skipTutorial ? 1 : 0
        };

        Session.Id = await _sessionRepository.CreateSessionAsync(Session, ct);

        if (skipTutorial)
        {
            await EnterSectionAsync(0, ct);
        }
        else
        {
            CurrentPhase = ExamPhase.WelcomeAudioCheck;
            PhaseRemainingTime = TimeSpan.FromMinutes(Math.Max(1, options.Blueprint.TutorialMinutes));
            CurrentSectionIndex = -1;
            RaiseStateChanged();
        }
    }

    public async Task TickAsync(TimeSpan elapsed, CancellationToken ct = default)
    {
        if (Session is null || CurrentPhase is ExamPhase.Hub or ExamPhase.ExamTermination or ExamPhase.Completed)
            return;

        switch (CurrentPhase)
        {
            case ExamPhase.WelcomeAudioCheck:
            case ExamPhase.MetadataVerification:
                PhaseRemainingTime -= elapsed;
                if (PhaseRemainingTime <= TimeSpan.Zero)
                {
                    PhaseRemainingTime = TimeSpan.Zero;
                    // 10-minute tutorial auto-starts Section 1 immediately
                    await EnterSectionAsync(0, ct);
                }
                else
                {
                    RaiseStateChanged();
                }
                break;

            case ExamPhase.InSection:
                if (CurrentSection is null || CurrentSection.IsLocked)
                    return;

                // Track per-item dwell time while actively viewing a question
                if (SectionSubState == SectionSubState.ActiveQuestion && CurrentQuestion is not null)
                {
                    CurrentQuestion.TimeSpentMs += (long)elapsed.TotalMilliseconds;
                }

                CurrentSection.RemainingTime -= elapsed;
                if (CurrentSection.RemainingTime <= TimeSpan.Zero)
                {
                    CurrentSection.RemainingTime = TimeSpan.Zero;
                    // Auto-lock section immediately; unused/zero time never carries over
                    await LockCurrentSectionAndAdvanceAsync(ct);
                }
                else
                {
                    RaiseStateChanged();
                }
                break;

            case ExamPhase.PostExamSurvey:
                PhaseRemainingTime -= elapsed;
                if (PhaseRemainingTime <= TimeSpan.Zero)
                {
                    PhaseRemainingTime = TimeSpan.Zero;
                    await EnterTerminationPhaseAsync(ct);
                }
                else
                {
                    RaiseStateChanged();
                }
                break;
        }
    }

    public async Task AdvanceFromWelcomeAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.WelcomeAudioCheck) return;
        CurrentPhase = ExamPhase.MetadataVerification;
        if (Session is not null)
        {
            Session.CurrentPhase = CurrentPhase;
            await _sessionRepository.UpdateSessionStateAsync(Session, ct);
        }
        RaiseStateChanged();
    }

    public async Task ReturnToWelcomeFromMetadataAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.MetadataVerification) return;
        CurrentPhase = ExamPhase.WelcomeAudioCheck;
        if (Session is not null)
        {
            Session.CurrentPhase = CurrentPhase;
            await _sessionRepository.UpdateSessionStateAsync(Session, ct);
        }
        RaiseStateChanged();
    }

    public async Task AdvanceFromMetadataAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.MetadataVerification) return;
        await EnterSectionAsync(0, ct);
    }

    private async Task EnterSectionAsync(int sectionIndex, CancellationToken ct)
    {
        if (sectionIndex < 0 || sectionIndex >= _sections.Count)
        {
            await EnterPostExamSurveyOrTerminationAsync(ct);
            return;
        }

        var secState = _sections[sectionIndex];
        if (secState.IsLocked)
            throw new InvalidOperationException("لا يمكن العودة إلى قسم تم إغلاقه مسبقاً.");

        if (!secState.IsLoaded)
        {
            MstPerformanceBand? bandToUse = (Blueprint?.IsAdaptiveMst == true && sectionIndex > 0)
                ? _nextMstBand
                : null;

            secState.AssignedBand = bandToUse;
            secState.Questions = await _assembler.AssembleSectionAsync(
                secState.Section,
                _usedQuestionIds,
                bandToUse,
                _customQuestionsPerSection,
                _sourceFilter,
                ct);
            if (secState.Questions.Count == 0)
                throw new InvalidOperationException($"لا توجد أسئلة كافية في بنك الأسئلة للقسم «{secState.Section.Title}». يرجى إضافة أو استيراد أسئلة أولاً.");
            secState.IsLoaded = true;
        }

        CurrentSectionIndex = sectionIndex;
        CurrentPhase = ExamPhase.InSection;
        SectionSubState = SectionSubState.ActiveQuestion;
        ActiveReviewFilter = ReviewFilterMode.None;
        _navigationQueue = Enumerable.Range(0, secState.Questions.Count).ToList();
        _queuePosition = 0;

        if (CurrentQuestion is not null)
            CurrentQuestion.Visited = true;

        if (Session is not null)
        {
            Session.CurrentPhase = CurrentPhase;
            Session.CurrentSectionOrder = secState.Section.SectionOrder;
            await _sessionRepository.UpdateSessionStateAsync(Session, ct);
        }

        RaiseStateChanged();
    }

    public void SelectOption(long optionId)
    {
        var qState = CurrentQuestion;
        if (qState is null || CurrentSection?.IsLocked == true)
            return;

        var option = qState.Question.Options.FirstOrDefault(o => o.Id == optionId);
        if (option is null) return;

        if (qState.FirstSelectedOptionId is null)
        {
            qState.FirstSelectedOptionId = option.Id;
            qState.FirstSelectedOptionLabel = option.Label;
        }
        else if (qState.SelectedOptionId.HasValue && qState.SelectedOptionId.Value != option.Id)
        {
            qState.AnswerChangeCount++;
        }

        qState.SelectedOptionId = option.Id;
        qState.SelectedOptionLabel = option.Label;
        RaiseStateChanged();
    }

    public void ToggleFlag()
    {
        var qState = CurrentQuestion;
        if (qState is null || CurrentSection?.IsLocked == true)
            return;

        qState.IsFlagged = !qState.IsFlagged;
        RaiseStateChanged();
    }

    public void MarkCurrentScrolledToBottom()
    {
        var qState = CurrentQuestion;
        if (qState is null || qState.HasScrolledToBottom)
            return;

        qState.HasScrolledToBottom = true;
        RaiseStateChanged();
    }

    public bool HasStimulusAudioPlayed(long stimulusId)
    {
        return CurrentSection?.PlayedStimulusIds.Contains(stimulusId) == true;
    }

    public void MarkStimulusAudioPlayed(long stimulusId)
    {
        if (CurrentSection is null) return;
        CurrentSection.PlayedStimulusIds.Add(stimulusId);
        foreach (var q in CurrentSection.Questions.Where(x => x.Question.StimulusId == stimulusId))
        {
            q.AudioPlayed = true;
        }
        RaiseStateChanged();
    }

    public void NavigatePrevious()
    {
        if (!CanGoPrevious) return;
        _queuePosition--;
        if (CurrentQuestion is not null)
            CurrentQuestion.Visited = true;
        RaiseStateChanged();
    }

    public async Task NavigateNextAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.InSection || CurrentSection is null || SectionSubState != SectionSubState.ActiveQuestion)
            return;

        if (_queuePosition < _navigationQueue.Count - 1)
        {
            _queuePosition++;
            if (CurrentQuestion is not null)
                CurrentQuestion.Visited = true;
            RaiseStateChanged();
            return;
        }

        // Reached the end of the active navigation queue
        if (ActiveReviewFilter != ReviewFilterMode.None)
        {
            // Return to Section Review Screen after traversing filtered review queue
            EnterSectionReviewScreen();
            return;
        }

        // Listening sections bypass Section Review Screen and lock immediately
        if (CurrentSection.Section.SectionType == SectionType.Listening || !CurrentSection.Section.AllowReview)
        {
            await LockCurrentSectionAndAdvanceAsync(ct);
            return;
        }

        EnterSectionReviewScreen();
    }

    public void EnterSectionReviewScreen()
    {
        if (CurrentPhase != ExamPhase.InSection || CurrentSection is null)
            return;
        if (CurrentSection.Section.SectionType == SectionType.Listening || !CurrentSection.Section.AllowReview)
            return;

        SectionSubState = SectionSubState.SectionReview;
        ActiveReviewFilter = ReviewFilterMode.None;
        RaiseStateChanged();
    }

    public void JumpToQuestionFromReview(int questionOrder)
    {
        if (CurrentPhase != ExamPhase.InSection || CurrentSection is null || CurrentSection.IsLocked)
            return;

        int index = CurrentSection.Questions.FindIndex(q => q.QuestionOrder == questionOrder);
        if (index < 0) return;

        // Jumping from Review Screen allows reviewing from that question forward and returning to Review
        _navigationQueue = Enumerable.Range(0, CurrentSection.Questions.Count).ToList();
        _queuePosition = index;
        ActiveReviewFilter = ReviewFilterMode.ReviewAll;
        SectionSubState = SectionSubState.ActiveQuestion;

        if (CurrentQuestion is not null)
            CurrentQuestion.Visited = true;

        RaiseStateChanged();
    }

    public bool StartFilteredReview(ReviewFilterMode filterMode)
    {
        if (CurrentPhase != ExamPhase.InSection || CurrentSection is null || CurrentSection.IsLocked)
            return false;

        List<int> indices = filterMode switch
        {
            ReviewFilterMode.ReviewAll => Enumerable.Range(0, CurrentSection.Questions.Count).ToList(),
            ReviewFilterMode.ReviewIncomplete => CurrentSection.Questions
                .Select((q, idx) => (q, idx))
                .Where(x => x.q.IsIncomplete)
                .Select(x => x.idx)
                .ToList(),
            ReviewFilterMode.ReviewFlagged => CurrentSection.Questions
                .Select((q, idx) => (q, idx))
                .Where(x => x.q.IsFlagged)
                .Select(x => x.idx)
                .ToList(),
            _ => new List<int>()
        };

        if (indices.Count == 0)
            return false;

        _navigationQueue = indices;
        _queuePosition = 0;
        ActiveReviewFilter = filterMode;
        SectionSubState = SectionSubState.ActiveQuestion;

        if (CurrentQuestion is not null)
            CurrentQuestion.Visited = true;

        RaiseStateChanged();
        return true;
    }

    public async Task LockCurrentSectionAndAdvanceAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.InSection || CurrentSection is null || CurrentSection.IsLocked)
            return;

        var lockingSection = CurrentSection;
        lockingSection.IsLocked = true;

        // Persist section responses immediately upon irreversible section lock
        if (Session is not null)
        {
            var responses = lockingSection.Questions.Select(q => new SessionResponse
            {
                SessionId = Session.Id,
                SectionOrder = lockingSection.Section.SectionOrder,
                QuestionId = q.Question.Id,
                QuestionOrder = q.QuestionOrder,
                SelectedOptionId = q.SelectedOptionId,
                FirstSelectedOptionId = q.FirstSelectedOptionId,
                IsFlagged = q.IsFlagged,
                Visited = q.Visited,
                ScrolledToBottom = q.HasScrolledToBottom,
                AudioPlayed = q.AudioPlayed,
                TimeSpentMs = q.TimeSpentMs,
                AnswerChangeCount = q.AnswerChangeCount
            });

            await _sessionRepository.SaveResponsesBatchAsync(Session.Id, responses, ct);
        }

        // MST inter-section routing
        if (Blueprint?.IsAdaptiveMst == true && lockingSection.Section.SectionType != SectionType.Listening)
        {
            _nextMstBand = _mstRouter.EvaluateSection(lockingSection);
        }

        SectionLocked?.Invoke(this, lockingSection);

        int nextSectionIndex = CurrentSectionIndex + 1;
        if (nextSectionIndex < _sections.Count)
        {
            await EnterSectionAsync(nextSectionIndex, ct);
        }
        else
        {
            await EnterPostExamSurveyOrTerminationAsync(ct);
        }
    }

    private async Task EnterPostExamSurveyOrTerminationAsync(CancellationToken ct)
    {
        if (_skipSurvey || (Blueprint?.SurveyMinutes ?? 0) <= 0)
        {
            await EnterTerminationPhaseAsync(ct);
            return;
        }

        CurrentPhase = ExamPhase.PostExamSurvey;
        CurrentSurveyIndex = 0;
        PhaseRemainingTime = TimeSpan.FromMinutes(Blueprint!.SurveyMinutes);

        if (Session is not null)
        {
            Session.CurrentPhase = CurrentPhase;
            await _sessionRepository.UpdateSessionStateAsync(Session, ct);
        }

        RaiseStateChanged();
    }

    public void SelectSurveyRating(int rating)
    {
        if (CurrentPhase != ExamPhase.PostExamSurvey) return;
        if (CurrentSurveyIndex < 0 || CurrentSurveyIndex >= SurveyItems.Count) return;
        SurveyItems[CurrentSurveyIndex].SelectedRating = rating;
        RaiseStateChanged();
    }

    public void SurveyPrevious()
    {
        if (CurrentPhase != ExamPhase.PostExamSurvey || CurrentSurveyIndex <= 0) return;
        CurrentSurveyIndex--;
        RaiseStateChanged();
    }

    public async Task SurveyNextAsync(CancellationToken ct = default)
    {
        if (CurrentPhase != ExamPhase.PostExamSurvey) return;
        if (CurrentSurveyIndex < SurveyItems.Count - 1)
        {
            CurrentSurveyIndex++;
            RaiseStateChanged();
            return;
        }

        await EnterTerminationPhaseAsync(ct);
    }

    public async Task SkipSurveyAsync(CancellationToken ct = default)
    {
        if (IsStrictMode) return; // Cannot skip survey in Strict Hall Simulation Mode
        await EnterTerminationPhaseAsync(ct);
    }

    private async Task EnterTerminationPhaseAsync(CancellationToken ct)
    {
        CurrentPhase = ExamPhase.ExamTermination;
        PhaseRemainingTime = TimeSpan.Zero;

        if (Session is not null)
        {
            Session.CurrentPhase = CurrentPhase;
            await _sessionRepository.UpdateSessionStateAsync(Session, ct);
        }

        RaiseStateChanged();
    }

    public async Task<ExamDiagnosticReport> FinalizeExamAsync(CancellationToken ct = default)
    {
        if (Session is null || Blueprint is null)
            throw new InvalidOperationException("لا توجد جلسة اختبار نشطة.");

        // Persist any unlocked sections just in case of emergency termination
        foreach (var sec in _sections.Where(s => s.IsLoaded && !s.IsLocked))
        {
            sec.IsLocked = true;
            var responses = sec.Questions.Select(q => new SessionResponse
            {
                SessionId = Session.Id,
                SectionOrder = sec.Section.SectionOrder,
                QuestionId = q.Question.Id,
                QuestionOrder = q.QuestionOrder,
                SelectedOptionId = q.SelectedOptionId,
                FirstSelectedOptionId = q.FirstSelectedOptionId,
                IsFlagged = q.IsFlagged,
                Visited = q.Visited,
                ScrolledToBottom = q.HasScrolledToBottom,
                AudioPlayed = q.AudioPlayed,
                TimeSpentMs = q.TimeSpentMs,
                AnswerChangeCount = q.AnswerChangeCount
            });
            await _sessionRepository.SaveResponsesBatchAsync(Session.Id, responses, ct);
        }

        Session.CompletedAt = DateTime.UtcNow;
        Session.CurrentPhase = ExamPhase.Completed;
        CurrentPhase = ExamPhase.Completed;

        await _sessionRepository.UpdateSessionStateAsync(Session, ct);

        FinalReport = _telemetryCalculator.BuildReport(Session, Blueprint, _sections);
        RaiseStateChanged();
        return FinalReport;
    }

    private static List<BlueprintSection> BuildEffectiveSections(
        List<BlueprintSection> orderedSections,
        ExamDomainFocus focus)
    {
        if (focus == ExamDomainFocus.All)
            return orderedSections;

        bool isVerbal = focus == ExamDomainFocus.VerbalOnly;
        string domainLabel = isVerbal ? "لفظي" : "كمي";
        string domainJson = isVerbal
            ? "{\"domains\":[\"لفظي\"],\"includeStimulusGroups\":true}"
            : "{\"domains\":[\"كمي\"]}";

        // Drop Listening sections when testing Verbal-only or Quantitative-only
        var nonListening = orderedSections.Where(s => s.SectionType != SectionType.Listening).ToList();
        if (nonListening.Count == 0)
            nonListening = orderedSections;

        // If the blueprint has multiple mixed sections (like Quick Sim / Full Qudrat),
        // prefer its sections matching the chosen domain; if none match (e.g. custom single section), convert them all!
        var targetType = isVerbal ? SectionType.Verbal : SectionType.Quantitative;
        var matching = nonListening.Where(s => s.SectionType == targetType).ToList();
        var sourceList = matching.Count > 0 ? matching : nonListening;

        var effective = new List<BlueprintSection>(sourceList.Count);
        for (int i = 0; i < sourceList.Count; i++)
        {
            var src = sourceList[i];
            effective.Add(new BlueprintSection
            {
                Id = src.Id,
                BlueprintId = src.BlueprintId,
                SectionOrder = i + 1,
                Title = sourceList.Count == 1
                    ? $"قسم {domainLabel}"
                    : $"القسم {i + 1}: {domainLabel}",
                SectionType = targetType,
                DurationMinutes = src.DurationMinutes,
                QuestionCount = src.QuestionCount,
                AllowFormulas = !isVerbal,
                AllowReview = src.AllowReview,
                DomainFilterJson = domainJson
            });
        }

        return effective;
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
