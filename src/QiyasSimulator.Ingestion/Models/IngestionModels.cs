using System.Text.Json.Serialization;

namespace QiyasSimulator.Ingestion.Models;

public sealed class RasterizedTile
{
    public int PageNumber { get; init; }
    public int ColumnIndex { get; init; } // 0 = Full Page, 1 = Right Column (RTL 1st), 2 = Left Column (RTL 2nd)
    public string ColumnLabel { get; init; } = "صفحة كاملة";
    public required string MasterImagePath { get; init; }
    public int MasterWidth { get; init; }
    public int MasterHeight { get; init; }
    public required string InferenceImagePath { get; init; }
    public int InferenceWidth { get; init; }
    public int InferenceHeight { get; init; }
}

public sealed class VlmPageExtractionResult
{
    [JsonPropertyName("is_question_page")]
    public bool IsQuestionPage { get; set; } = true;

    [JsonPropertyName("stimulus_text")]
    public string StimulusText { get; set; } = string.Empty;

    [JsonPropertyName("trailing_stimulus_text")]
    public string TrailingStimulusText { get; set; } = string.Empty;

    [JsonPropertyName("questions")]
    public List<VlmExtractedQuestionDto> Questions { get; set; } = new();
}

public sealed class VlmExtractedQuestionDto
{
    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "كمي";

    [JsonPropertyName("sub_skill")]
    public string SubSkill { get; set; } = "عام";

    [JsonPropertyName("difficulty")]
    public int Difficulty { get; set; } = 3;

    [JsonPropertyName("instruction_header")]
    public string InstructionHeader { get; set; } = "أسئلة الاختيار من متعدد";

    [JsonPropertyName("stem")]
    public string Stem { get; set; } = string.Empty;

    [JsonPropertyName("stimulus_text")]
    public string? StimulusText { get; set; }

    [JsonPropertyName("option_a")]
    public string OptionA { get; set; } = string.Empty;

    [JsonPropertyName("option_b")]
    public string OptionB { get; set; } = string.Empty;

    [JsonPropertyName("option_c")]
    public string OptionC { get; set; } = string.Empty;

    [JsonPropertyName("option_d")]
    public string OptionD { get; set; } = string.Empty;

    [JsonPropertyName("explanation")]
    public string Explanation { get; set; } = string.Empty;

    [JsonPropertyName("correct_label")]
    public string CorrectLabel { get; set; } = string.Empty;

    [JsonPropertyName("diagram_bbox")]
    public int[]? DiagramBbox { get; set; }
}

public sealed class TileExtractionOutcome
{
    public required RasterizedTile Tile { get; init; }
    public bool Succeeded { get; init; }
    public bool Retried { get; init; }
    public string? ErrorMessage { get; init; }
    public string RawResponse { get; init; } = string.Empty;
    public VlmPageExtractionResult? ParsedResult { get; init; }
}

public sealed class IngestionProgressReport
{
    public int ProcessedTiles { get; init; }
    public int TotalTiles { get; init; }
    public string CurrentTileLabel { get; init; } = string.Empty;
    public string StatusMessage { get; init; } = string.Empty;
}

public sealed class PendingVerificationItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string SourcePdfName { get; set; } = string.Empty;
    public int PageNumber { get; set; }
    public string ColumnLabel { get; set; } = "صفحة كاملة";
    public string MasterImagePath { get; set; } = string.Empty;
    public int MasterWidth { get; set; }
    public int MasterHeight { get; set; }

    public string StimulusText { get; set; } = string.Empty;
    public string Domain { get; set; } = "كمي";
    public string SubSkill { get; set; } = "عام";
    public int DifficultyTier { get; set; } = 3;
    public string InstructionHeader { get; set; } = "أسئلة الاختيار من متعدد";
    public string InstructionText { get; set; } = string.Empty;
    public string StemText { get; set; } = string.Empty;
    public string OptionA { get; set; } = string.Empty;
    public string OptionB { get; set; } = string.Empty;
    public string OptionC { get; set; } = string.Empty;
    public string OptionD { get; set; } = string.Empty;
    public string CorrectLabel { get; set; } = "أ";
    public string ExplanationText { get; set; } = string.Empty;

    public bool HasDiagram { get; set; }
    public int BboxYMin { get; set; } = 150;
    public int BboxXMin { get; set; } = 150;
    public int BboxYMax { get; set; } = 500;
    public int BboxXMax { get; set; } = 850;
    public string? CroppedDiagramRelativePath { get; set; }

    public bool NeedsManualAttention { get; set; }
    public string? WarningMessage { get; set; }
    public bool IsApproved { get; set; }
}
