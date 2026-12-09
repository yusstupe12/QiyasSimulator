namespace QiyasSimulator.Core.Models;

public sealed class Question
{
    public long Id { get; set; }
    public long? StimulusId { get; set; }
    public string Domain { get; set; } = "كمي";
    public string SubSkill { get; set; } = "عام";
    public int DifficultyTier { get; set; } = 3;
    public double IrtDifficultyB { get; set; } = 0.0;
    public string InstructionHeader { get; set; } = "أسئلة الاختيار من متعدد";
    public string InstructionText { get; set; } = string.Empty;
    public string StemText { get; set; } = string.Empty;
    public string? DiagramPath { get; set; }
    public string CorrectOptionLabel { get; set; } = "أ";
    public string ExplanationText { get; set; } = string.Empty;
    public string? SourcePdfName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Stimulus? Stimulus { get; set; }
    public List<QuestionOption> Options { get; set; } = new();
}
