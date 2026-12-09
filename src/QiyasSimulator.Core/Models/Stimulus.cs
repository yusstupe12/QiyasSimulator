using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class Stimulus
{
    public long Id { get; set; }
    public StimulusType Type { get; set; } = StimulusType.None;
    public string Title { get; set; } = string.Empty;
    public string ContentArabic { get; set; } = string.Empty;
    public string? MediaPath { get; set; }
    public int PreReadSeconds { get; set; } = 15;
}
