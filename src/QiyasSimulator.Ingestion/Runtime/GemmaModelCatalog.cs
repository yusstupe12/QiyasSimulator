namespace QiyasSimulator.Ingestion.Runtime;

public sealed record GemmaModelSpec(
    GemmaQualityTier Tier,
    string DisplayNameArabic,
    string ShortNoteArabic,
    string ModelFileName,
    string ModelDownloadUrl,
    double ModelSizeMb,
    string MmprojFileName,
    string MmprojDownloadUrl,
    double MmprojSizeMb)
{
    public double TotalDownloadGb => Math.Round((ModelSizeMb + MmprojSizeMb) / 1024.0, 2);
}

public static class GemmaModelCatalog
{
    private const string GemmaHfBase = "https://huggingface.co/unsloth/gemma-4-E2B-it-GGUF/resolve/main";
    private const string Qwen3VlHfBase = "https://huggingface.co/unsloth/Qwen3-VL-2B-Instruct-GGUF/resolve/main";

    public const string GemmaMmprojFile = "mmproj-F16.gguf";
    public const string GemmaMmprojUrl = $"{GemmaHfBase}/mmproj-F16.gguf";
    public const double GemmaMmprojSizeMb = 940.0;

    // Distinct local filename so Qwen3-VL projector never overwrites Gemma 4 projector in LocalAI\models
    public const string Qwen3VlMmprojFile = "qwen3-vl-2b-mmproj-F16.gguf";
    public const string Qwen3VlMmprojUrl = $"{Qwen3VlHfBase}/mmproj-F16.gguf";
    public const double Qwen3VlMmprojSizeMb = 781.4;

    // Pinned verified fallback builds from ggml-org/llama.cpp (also checks bundled _CommonRedist first, then GitHub API)
    public const string FallbackLlamaTag = "b13098";
    public const string FallbackLlamaCpuZipUrl = $"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/llama-{FallbackLlamaTag}-bin-win-cpu-x64.zip";
    public const string FallbackLlamaVulkanZipUrl = $"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/llama-{FallbackLlamaTag}-bin-win-vulkan-x64.zip";

    public static readonly IReadOnlyList<GemmaModelSpec> AllTiers =
    [
        new(
            GemmaQualityTier.BudgetFast,
            "سريع للأجهزة الاقتصادية — Qwen3-VL 2B (١٫٨ جيجابايت)",
            "أسرع بـ 3 أضعاف على الأجهزة الضعيفة والبطاقات المدمجة أو 2-4 جيجابايت مع دقة ممتازة للعربية والرياضيات",
            "Qwen3-VL-2B-Instruct-UD-Q4_K_XL.gguf",
            $"{Qwen3VlHfBase}/Qwen3-VL-2B-Instruct-UD-Q4_K_XL.gguf",
            1077.4,
            Qwen3VlMmprojFile,
            Qwen3VlMmprojUrl,
            Qwen3VlMmprojSizeMb),

        new(
            GemmaQualityTier.Economy,
            "اقتصادي — Gemma 4 E2B (٣٫٧ جيجابايت)",
            "نسخة Gemma 4 المضغوطة للأجهزة المتوسطة",
            "gemma-4-E2B-it-UD-Q3_K_XL.gguf",
            $"{GemmaHfBase}/gemma-4-E2B-it-UD-Q3_K_XL.gguf",
            2788.3,
            GemmaMmprojFile,
            GemmaMmprojUrl,
            GemmaMmprojSizeMb),

        new(
            GemmaQualityTier.Balanced,
            "متوازن — Gemma 4 E2B (٣٫٩ جيجابايت)",
            "أفضل توازن بين السرعة ودقة قراءة العربية والكسور والجذور (بطاقة رسومية 6+ جيجابايت)",
            "gemma-4-E2B-it-UD-Q4_K_XL.gguf",
            $"{GemmaHfBase}/gemma-4-E2B-it-UD-Q4_K_XL.gguf",
            3037.0,
            GemmaMmprojFile,
            GemmaMmprojUrl,
            GemmaMmprojSizeMb),

        new(
            GemmaQualityTier.HighAccuracy,
            "دقة عالية — Gemma 4 E2B (٤٫١ جيجابايت)",
            "أعلى دقة للرموز الرياضية والصفحات المزدحمة (يتطلب رام 16+ جيجابايت وبطاقة رسومية قوية)",
            "gemma-4-E2B-it-Q5_K_M.gguf",
            $"{GemmaHfBase}/gemma-4-E2B-it-Q5_K_M.gguf",
            3200.6,
            GemmaMmprojFile,
            GemmaMmprojUrl,
            GemmaMmprojSizeMb)
    ];

    public static GemmaModelSpec GetSpec(GemmaQualityTier tier) =>
        AllTiers.First(t => t.Tier == tier);
}
