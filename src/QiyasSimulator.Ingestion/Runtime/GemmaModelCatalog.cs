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
    private const string HfBase = "https://huggingface.co/unsloth/gemma-4-E2B-it-GGUF/resolve/main";
    public const string MmprojFile = "mmproj-F16.gguf";
    public const string MmprojUrl = $"{HfBase}/{MmprojFile}";
    public const double MmprojSizeMb = 940.0;

    // Pinned verified fallback builds from ggml-org/llama.cpp (also checks GitHub API for latest release first)
    public const string FallbackLlamaTag = "b13098";
    public const string FallbackLlamaCpuZipUrl = $"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/llama-{FallbackLlamaTag}-bin-win-cpu-x64.zip";
    public const string FallbackLlamaVulkanZipUrl = $"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/llama-{FallbackLlamaTag}-bin-win-vulkan-x64.zip";

    public static readonly IReadOnlyList<GemmaModelSpec> AllTiers =
    [
        new(
            GemmaQualityTier.Economy,
            "اقتصادي — للأجهزة المحدودة (٣٫٧ جيجابايت)",
            "أصغر حجم مستقر يحافظ على دقة العربية والرياضيات (مناسب لرام ٨ جيجابايت)",
            "gemma-4-E2B-it-UD-Q3_K_XL.gguf",
            $"{HfBase}/gemma-4-E2B-it-UD-Q3_K_XL.gguf",
            2788.3,
            MmprojFile,
            MmprojUrl,
            MmprojSizeMb),

        new(
            GemmaQualityTier.Balanced,
            "متوازن — موصى به (٣٫٩ جيجابايت)",
            "أفضل توازن بين السرعة ودقة قراءة العربية والكسور والجذور",
            "gemma-4-E2B-it-UD-Q4_K_XL.gguf",
            $"{HfBase}/gemma-4-E2B-it-UD-Q4_K_XL.gguf",
            3037.0,
            MmprojFile,
            MmprojUrl,
            MmprojSizeMb),

        new(
            GemmaQualityTier.HighAccuracy,
            "دقة عالية — للأجهزة القوية (٤٫١ جيجابايت)",
            "أعلى دقة للرموز الرياضية والصفحات المزدحمة (يتطلب رام ١٦+ جيجابايت)",
            "gemma-4-E2B-it-Q5_K_M.gguf",
            $"{HfBase}/gemma-4-E2B-it-Q5_K_M.gguf",
            3200.6,
            MmprojFile,
            MmprojUrl,
            MmprojSizeMb)
    ];

    public static GemmaModelSpec GetSpec(GemmaQualityTier tier) =>
        AllTiers.First(t => t.Tier == tier);
}
