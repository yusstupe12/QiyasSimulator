using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.App.ViewModels;

public sealed partial class AnalyticsViewModel : ObservableObject
{
    private readonly IExamSessionRepository _sessionRepo;
    private readonly IBlueprintRepository _blueprintRepo;
    private readonly IQuestionBankRepository _questionRepo;
    private readonly TelemetryCalculator _telemetryCalculator;

    private bool _suppressSessionReload;

    public AnalyticsViewModel(
        IExamSessionRepository sessionRepo,
        IBlueprintRepository blueprintRepo,
        IQuestionBankRepository questionRepo,
        TelemetryCalculator telemetryCalculator)
    {
        _sessionRepo = sessionRepo;
        _blueprintRepo = blueprintRepo;
        _questionRepo = questionRepo;
        _telemetryCalculator = telemetryCalculator;
    }

    public ObservableCollection<ExamSession> PastSessions { get; } = new();

    [ObservableProperty] private ExamSession? _selectedSession;
    [ObservableProperty] private ExamDiagnosticReport? _currentReport;
    [ObservableProperty] private string _overallScaledDisplay = "—";
    [ObservableProperty] private string _overallRawDisplay = "—";
    [ObservableProperty] private string _quantitativeScoreDisplay = "—";
    [ObservableProperty] private string _verbalScoreDisplay = "—";
    [ObservableProperty] private string _correctSummaryDisplay = "—";
    [ObservableProperty] private string _avgTimeDisplay = "—";
    [ObservableProperty] private string _avgCorrectTimeDisplay = "—";
    [ObservableProperty] private string _avgMissedTimeDisplay = "—";
    [ObservableProperty] private string _flaggedSummaryDisplay = "—";
    [ObservableProperty] private string _unansweredDisplay = "—";
    [ObservableProperty] private string _wrongToRightDisplay = "٠";
    [ObservableProperty] private string _rightToWrongDisplay = "٠";
    [ObservableProperty] private string _wrongToWrongDisplay = "٠";
    [ObservableProperty] private string _totalChangesDisplay = "٠";
    [ObservableProperty] private bool _hasReport;
    [ObservableProperty] private bool _hasAnySessions;

    partial void OnSelectedSessionChanged(ExamSession? value)
    {
        if (!_suppressSessionReload && value is not null)
        {
            _ = LoadReportForSessionAsync(value);
        }
    }

    partial void OnCurrentReportChanged(ExamDiagnosticReport? value)
    {
        HasReport = value is not null;
        if (value is null) return;

        OverallScaledDisplay = ArabicDigits.Convert($"{value.OverallScaledScore:F1} / 100");
        OverallRawDisplay = ArabicDigits.Convert($"الدقة: {value.OverallPercentage:F1}٪");
        QuantitativeScoreDisplay = value.QuantitativeScaledScore.HasValue
            ? ArabicDigits.Convert($"{value.QuantitativeScaledScore.Value:F1} / 100")
            : "غير مدرج";
        VerbalScoreDisplay = value.VerbalScaledScore.HasValue
            ? ArabicDigits.Convert($"{value.VerbalScaledScore.Value:F1} / 100")
            : "غير مدرج";
        CorrectSummaryDisplay = ArabicDigits.Convert($"{value.CorrectCount} من {value.TotalQuestions}");
        AvgTimeDisplay = ArabicDigits.Convert($"{value.AverageTimePerQuestionSeconds:F1} ثانية");
        AvgCorrectTimeDisplay = ArabicDigits.Convert($"{value.AverageTimeOnCorrectSeconds:F1} ثانية");
        AvgMissedTimeDisplay = ArabicDigits.Convert($"{value.AverageTimeOnMissedSeconds:F1} ثانية");
        FlaggedSummaryDisplay = ArabicDigits.Convert($"{value.FlaggedCorrect} من {value.FlaggedTotal} ({value.FlaggedAccuracyPercent:F1}٪)");
        UnansweredDisplay = ArabicDigits.Format(value.UnansweredCount);
        WrongToRightDisplay = ArabicDigits.Format(value.AnswerChanges.WrongToRight);
        RightToWrongDisplay = ArabicDigits.Format(value.AnswerChanges.RightToWrong);
        WrongToWrongDisplay = ArabicDigits.Format(value.AnswerChanges.WrongToWrong);
        TotalChangesDisplay = ArabicDigits.Format(value.AnswerChanges.TotalChanges);
    }

    public async Task LoadSessionsAsync(ExamDiagnosticReport? freshReport = null)
    {
        var sessions = await _sessionRepo.GetCompletedSessionsAsync();
        PastSessions.Clear();
        foreach (var s in sessions)
            PastSessions.Add(s);

        HasAnySessions = PastSessions.Count > 0;

        if (freshReport is not null)
        {
            CurrentReport = freshReport;
            var matching = PastSessions.FirstOrDefault(s => s.Id == freshReport.SessionId);
            if (matching is not null)
            {
                _suppressSessionReload = true;
                SelectedSession = matching;
                _suppressSessionReload = false;
            }
            return;
        }

        if (PastSessions.Count > 0 && SelectedSession is null)
        {
            SelectedSession = PastSessions[0];
        }
    }

    private async Task LoadReportForSessionAsync(ExamSession session)
    {
        var responses = await _sessionRepo.GetSessionResponsesAsync(session.Id);
        var qIds = responses.Select(r => r.QuestionId).Distinct().ToList();
        var questions = await _questionRepo.GetQuestionsByIdsAsync(qIds);
        var qMap = questions.ToDictionary(q => q.Id);
        var blueprint = await _blueprintRepo.GetBlueprintByIdAsync(session.BlueprintId);

        CurrentReport = _telemetryCalculator.BuildReportFromPersisted(session, blueprint, responses, qMap);
    }
}
