using QiyasSimulator.Core.Enums;

namespace QiyasSimulator.Core.Models;

public sealed class SurveyItem
{
    public int Index { get; init; }
    public string Statement { get; init; } = string.Empty;
    public int? SelectedRating { get; set; }

    public static readonly string[] ArabicLikertLabels =
    [
        "موافق بشدة",
        "موافق",
        "محايد",
        "غير موافق",
        "غير موافق بشدة"
    ];

    public static List<SurveyItem> CreateDefaultQiyasSurvey() =>
    [
        new() { Index = 1, Statement = "كانت تعليمات الاختبار واضحة ومفهومة قبل بدء الأقسام." },
        new() { Index = 2, Statement = "كان وضوح النص والمعادلات الرياضية والأشكال الهندسية على الشاشة مناسباً." },
        new() { Index = 3, Statement = "كان الانتقال بين الأسئلة واستخدام شاشة المراجعة سهلاً وسلساً." },
        new() { Index = 4, Statement = "كانت جودة الصوت ووضوحه مناسبة أثناء اختبار الاستماع." },
        new() { Index = 5, Statement = "بشكل عام، ساعدتني بيئة المحاكاة على التأقلم مع نظام اختبار قياس المحوسب." }
    ];
}

public sealed class QuestionPack
{
    public string PackVersion { get; set; } = "1.0";
    public string PackName { get; set; } = "حزمة أسئلة قياس";
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public List<QuestionPackStimulus> Stimuli { get; set; } = new();
    public List<QuestionPackItem> Questions { get; set; } = new();
}

public sealed class QuestionPackStimulus
{
    public string Key { get; set; } = string.Empty;
    public StimulusType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ContentArabic { get; set; } = string.Empty;
    public string? MediaFileName { get; set; }
    public int PreReadSeconds { get; set; } = 15;
}

public sealed class QuestionPackItem
{
    public string? StimulusKey { get; set; }
    public string Domain { get; set; } = "كمي";
    public string SubSkill { get; set; } = "عام";
    public int DifficultyTier { get; set; } = 3;
    public double IrtDifficultyB { get; set; }
    public string InstructionHeader { get; set; } = "أسئلة الاختيار من متعدد";
    public string InstructionText { get; set; } = string.Empty;
    public string StemText { get; set; } = string.Empty;
    public string? DiagramFileName { get; set; }
    public string CorrectOptionLabel { get; set; } = "أ";
    public string ExplanationText { get; set; } = string.Empty;
    public string? SourcePdfName { get; set; }
    public List<QuestionPackOption> Options { get; set; } = new();
}

public sealed class QuestionPackOption
{
    public string Label { get; set; } = string.Empty;
    public int OptionOrder { get; set; }
    public string OptionText { get; set; } = string.Empty;
}
