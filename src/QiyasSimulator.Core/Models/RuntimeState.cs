using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class RuntimeQuestionState
{
    public required Question Question { get; init; }
    public int SectionOrder { get; init; }
    public int QuestionOrder { get; init; }

    public bool Visited { get; set; }
    public bool HasScrolledToBottom { get; set; }
    public long? SelectedOptionId { get; set; }
    public string? SelectedOptionLabel { get; set; }
    public long? FirstSelectedOptionId { get; set; }
    public string? FirstSelectedOptionLabel { get; set; }
    public bool IsFlagged { get; set; }
    public long TimeSpentMs { get; set; }
    public int AnswerChangeCount { get; set; }
    public bool AudioPlayed { get; set; }

    public bool IsIncomplete => SelectedOptionId is null;
}

public sealed class RuntimeSectionState
{
    public required BlueprintSection Section { get; init; }
    public List<RuntimeQuestionState> Questions { get; set; } = new();
    public bool IsLocked { get; set; }
    public bool IsLoaded { get; set; }
    public TimeSpan RemainingTime { get; set; }
    public MstPerformanceBand? AssignedBand { get; set; }
    public HashSet<long> PlayedStimulusIds { get; } = new();

    public int TotalQuestions => Questions.Count;
    public int IncompleteCount => Questions.Count(q => q.IsIncomplete);
    public int FlaggedCount => Questions.Count(q => q.IsFlagged);
}
