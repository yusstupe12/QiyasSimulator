namespace QiyasSimulator.Core.Models;

public sealed class QuestionOption
{
    public long Id { get; set; }
    public long QuestionId { get; set; }
    public string Label { get; set; } = string.Empty;
    public int OptionOrder { get; set; }
    public string OptionText { get; set; } = string.Empty;
}
