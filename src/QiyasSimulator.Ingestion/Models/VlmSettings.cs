namespace QiyasSimulator.Ingestion.Models;

public enum PageLayoutMode
{
    /// <summary>
    /// Automatically strips headers/footers and empty margins to zoom tightly onto question cards,
    /// and only splits vertically into 2 RTL columns if a tall dense 2-column gutter is detected.
    /// </summary>
    AutoSmartCrop = 0,

    /// <summary>
    /// Sends the full page intact (tightly trimmed of outer white margins) without column splitting.
    /// </summary>
    FullPageNoSplit = 1,

    /// <summary>
    /// Forces vertical 2-column RTL splitting (Right Column -> Left Column) with 4% overlap.
    /// Best for dense 2-column printed Qiyas books.
    /// </summary>
    SplitTwoColumnsRtl = 2
}

public sealed record LayoutModeOption(PageLayoutMode Mode, string DisplayNameArabic);

public sealed class VlmSettings
{
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";
    public string ApiKey { get; set; } = "local-gemma";
    public string Model { get; set; } = "gemma4:e2b";
    public bool UseStrictJsonSchema { get; set; } = true;
    public bool DisableThinking { get; set; } = true;
    public string ImageDetail { get; set; } = "high";
    public int MaxInferenceLongestEdgePx { get; set; } = 1280;
    public PageLayoutMode LayoutMode { get; set; } = PageLayoutMode.AutoSmartCrop;
    public bool CleanFaintWatermarks { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>Backwards-compatible convenience flag mapped to LayoutMode.</summary>
    public bool AutoSplitTwoColumns
    {
        get => LayoutMode == PageLayoutMode.SplitTwoColumnsRtl;
        set => LayoutMode = value ? PageLayoutMode.SplitTwoColumnsRtl : PageLayoutMode.AutoSmartCrop;
    }

    public static readonly LayoutModeOption[] LayoutModeOptions =
    [
        new(PageLayoutMode.AutoSmartCrop, "قص ذكي تلقائي (موصى به)"),
        new(PageLayoutMode.FullPageNoSplit, "صفحة كاملة بدون تقسيم"),
        new(PageLayoutMode.SplitTwoColumnsRtl, "تقسيم عمودين (يمين ← يسار)")
    ];

    public static readonly string[] RecommendedSmallModels =
    [
        "gemma4:e2b",
        "gemma-4-E2B-it",
        "gemma-3n-E2B",
        "Qwen3-VL-2B-Instruct",
        "LFM2.5-VL-450M"
    ];

    public static readonly (string Name, string BaseUrl, string DefaultModel)[] ServerPresets =
    [
        ("Ollama (الافتراضي - Gemma 4 E2B)", "http://localhost:11434/v1", "gemma4:e2b"),
        ("llama.cpp Server (GGUF)", "http://localhost:8080/v1", "gemma-4-E2B-it"),
        ("LM Studio", "http://localhost:1234/v1", "gemma-4-e2b-it")
    ];
}
