using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class BlueprintSection
{
    public long Id { get; set; }
    public long BlueprintId { get; set; }
    public int SectionOrder { get; set; }
    public string Title { get; set; } = string.Empty;
    public SectionType SectionType { get; set; } = SectionType.Standard;
    public int DurationMinutes { get; set; } = 25;
    public int QuestionCount { get; set; } = 24;
    public bool AllowFormulas { get; set; }
    public bool AllowReview { get; set; } = true;
    public string DomainFilterJson { get; set; } = "{}";
}

public sealed class ExamBlueprint
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int TutorialMinutes { get; set; } = 10;
    public int SurveyMinutes { get; set; } = 5;
    public bool IsAdaptiveMst { get; set; }
    public List<BlueprintSection> Sections { get; set; } = new();

    public int TotalQuestions => Sections.Sum(s => s.QuestionCount);
    public int TotalExamMinutes => Sections.Sum(s => s.DurationMinutes);
    public int TotalDurationWithOverheadMinutes => TutorialMinutes + TotalExamMinutes + SurveyMinutes;
}

public sealed class DomainFilterSpec
{
    public List<string>? Domains { get; set; }
    public Dictionary<string, int>? SubSkillQuotas { get; set; }
    public List<int>? DifficultyTiers { get; set; }
    public bool IncludeStimulusGroups { get; set; } = true;
}
