using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class ExamSession
{
    public long Id { get; set; }
    public long BlueprintId { get; set; }
    public string BlueprintName { get; set; } = string.Empty;
    public string ExamineeName { get; set; } = string.Empty;
    public ExamMode Mode { get; set; } = ExamMode.StrictHallSimulation;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public ExamPhase CurrentPhase { get; set; } = ExamPhase.WelcomeAudioCheck;
    public int CurrentSectionOrder { get; set; }
}

public sealed class SessionResponse
{
    public long Id { get; set; }
    public long SessionId { get; set; }
    public int SectionOrder { get; set; }
    public long QuestionId { get; set; }
    public int QuestionOrder { get; set; }
    public long? SelectedOptionId { get; set; }
    public long? FirstSelectedOptionId { get; set; }
    public bool IsFlagged { get; set; }
    public bool Visited { get; set; }
    public bool ScrolledToBottom { get; set; }
    public bool AudioPlayed { get; set; }
    public long TimeSpentMs { get; set; }
    public int AnswerChangeCount { get; set; }
}
