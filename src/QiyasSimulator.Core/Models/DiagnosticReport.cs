using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class AnswerChangeMatrix
{
    public int WrongToRight { get; set; }
    public int RightToWrong { get; set; }
    public int WrongToWrong { get; set; }
    public int TotalChanges => WrongToRight + RightToWrong + WrongToWrong;
}

public sealed class SectionDiagnostic
{
    public int SectionOrder { get; set; }
    public string SectionTitle { get; set; } = string.Empty;
    public SectionType SectionType { get; set; }
    public int TotalQuestions { get; set; }
    public int AnsweredCount { get; set; }
    public int CorrectCount { get; set; }
    public double AccuracyPercent => TotalQuestions > 0 ? Math.Round(100.0 * CorrectCount / TotalQuestions, 1) : 0;
    public double AverageTimeSeconds { get; set; }
    public MstPerformanceBand? MstBand { get; set; }
}

public sealed class SubSkillDiagnostic
{
    public string Domain { get; set; } = string.Empty;
    public string SubSkill { get; set; } = string.Empty;
    public int TotalQuestions { get; set; }
    public int CorrectCount { get; set; }
    public double AccuracyPercent => TotalQuestions > 0 ? Math.Round(100.0 * CorrectCount / TotalQuestions, 1) : 0;
    public double AverageTimeSeconds { get; set; }
}

public sealed class QuestionReviewDetail
{
    public int SectionOrder { get; set; }
    public string SectionTitle { get; set; } = string.Empty;
    public int QuestionOrder { get; set; }
    public required Question Question { get; init; }
    public string? SelectedOptionLabel { get; set; }
    public string? SelectedOptionText { get; set; }
    public string? FirstSelectedOptionLabel { get; set; }
    public string CorrectOptionLabel { get; set; } = string.Empty;
    public string CorrectOptionText { get; set; } = string.Empty;
    public bool IsCorrect { get; set; }
    public bool IsUnanswered { get; set; }
    public bool IsFlagged { get; set; }
    public double TimeSpentSeconds { get; set; }
    public int AnswerChangeCount { get; set; }
}

public sealed class ExamDiagnosticReport
{
    public long SessionId { get; set; }
    public string BlueprintName { get; set; } = string.Empty;
    public string ExamineeName { get; set; } = string.Empty;
    public ExamMode Mode { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime CompletedAt { get; set; }

    public int TotalQuestions { get; set; }
    public int CorrectCount { get; set; }
    public int IncorrectCount { get; set; }
    public int UnansweredCount { get; set; }

    public double OverallPercentage => TotalQuestions > 0 ? Math.Round(100.0 * CorrectCount / TotalQuestions, 1) : 0;
    public double OverallScaledScore { get; set; }
    public double? QuantitativeScaledScore { get; set; }
    public double? VerbalScaledScore { get; set; }

    public double AverageTimePerQuestionSeconds { get; set; }
    public double AverageTimeOnCorrectSeconds { get; set; }
    public double AverageTimeOnMissedSeconds { get; set; }

    public int FlaggedTotal { get; set; }
    public int FlaggedCorrect { get; set; }
    public double FlaggedAccuracyPercent => FlaggedTotal > 0 ? Math.Round(100.0 * FlaggedCorrect / FlaggedTotal, 1) : 0;

    public AnswerChangeMatrix AnswerChanges { get; set; } = new();
    public List<SectionDiagnostic> SectionBreakdowns { get; set; } = new();
    public List<SubSkillDiagnostic> SubSkillBreakdowns { get; set; } = new();
    public List<QuestionReviewDetail> QuestionReviews { get; set; } = new();
}
