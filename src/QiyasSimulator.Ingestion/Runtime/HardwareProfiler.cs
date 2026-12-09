using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.Ingestion.Runtime;

public enum GemmaQualityTier
{
    /// <summary>Unsloth Dynamic 3-bit XL (2.79 GB + 0.94 GB vision) — smallest tier that preserves Arabic &amp; JSON accuracy.</summary>
    Economy = 0,

    /// <summary>Unsloth Dynamic 4-bit XL (3.04 GB + 0.94 GB vision) — best quality-to-size balance for Arabic OCR &amp; math.</summary>
    Balanced = 1,

    /// <summary>Q5_K_M (3.20 GB + 0.94 GB vision) — maximum crispness for dense Arabic equations on 16GB+ systems.</summary>
    HighAccuracy = 2
}

public sealed class HardwareProfile
{
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    public int LogicalCores { get; init; }
    public string GpuName { get; init; } = "المعالج الرئيسي (CPU)";
    public double EstimatedGpuVramGb { get; init; }
    public bool HasDedicatedVulkanGpu { get; init; }
    public GemmaQualityTier RecommendedTier { get; init; }
    public int RecommendedContextTokens { get; init; }
    public int RecommendedCpuThreads { get; init; }
    public int RecommendedMaxImageEdgePx { get; init; }
    public bool UseGpuOffload { get; init; }

    public string SummaryArabic
    {
        get
        {
            string tierName = RecommendedTier switch
            {
                GemmaQualityTier.Economy => "الاقتصادي (للأجهزة المتوسطة/الضعيفة)",
                GemmaQualityTier.HighAccuracy => "الدقة العالية",
                _ => "المتوازن (موصى به)"
            };
            string accel = UseGpuOffload
                ? $"بطاقة رسومية ({GpuName})"
                : "المعالج المركزي (بدون بطاقة رسومية مخصصة)";
            return ArabicDigits.Convert(
                $"مواصفات جهازك: {TotalRamGb:F0} جيجابايت رام • {accel} • الوضع المقترح: {tierName}");
        }
    }
}

[SupportedOSPlatform("windows")]
public static class HardwareProfiler
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public static HardwareProfile Detect()
    {
        var (totalRamGb, availRamGb) = ReadPhysicalMemoryGb();
        int cores = Math.Max(2, Environment.ProcessorCount);
        var (gpuName, vramGb, isDedicated) = DetectBestGpu();

        // Hardware-conscious tier selection: smallest stable quantization that won't degrade Arabic math OCR
        GemmaQualityTier tier;
        int ctxTokens;
        int maxImageEdge;
        bool useGpu = isDedicated && vramGb >= 4.0;

        if (totalRamGb < 10.0 && !useGpu)
        {
            tier = GemmaQualityTier.Economy;
            ctxTokens = 3072; // Strictly cap KV cache so 8GB laptops never swap/crash
            maxImageEdge = 1024;
        }
        else if (totalRamGb >= 16.0 && (vramGb >= 6.0 || totalRamGb >= 24.0))
        {
            tier = GemmaQualityTier.HighAccuracy;
            ctxTokens = 4096;
            maxImageEdge = 1280;
        }
        else
        {
            tier = GemmaQualityTier.Balanced;
            ctxTokens = 4096;
            maxImageEdge = 1152;
        }

        // Leave breathing room for Windows + WPF UI responsiveness
        int optimalThreads = Math.Clamp(cores >= 8 ? cores / 2 : Math.Max(2, cores - 2), 2, 8);

        return new HardwareProfile
        {
            TotalRamGb = Math.Round(totalRamGb, 1),
            AvailableRamGb = Math.Round(availRamGb, 1),
            LogicalCores = cores,
            GpuName = gpuName,
            EstimatedGpuVramGb = Math.Round(vramGb, 1),
            HasDedicatedVulkanGpu = isDedicated,
            RecommendedTier = tier,
            RecommendedContextTokens = ctxTokens,
            RecommendedCpuThreads = optimalThreads,
            RecommendedMaxImageEdgePx = maxImageEdge,
            UseGpuOffload = useGpu
        };
    }

    private static (double TotalGb, double AvailGb) ReadPhysicalMemoryGb()
    {
        try
        {
            var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                const double gb = 1024.0 * 1024.0 * 1024.0;
                return (mem.ullTotalPhys / gb, mem.ullAvailPhys / gb);
            }
        }
        catch { }

        double fallback = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0);
        return (Math.Max(4.0, fallback), Math.Max(2.0, fallback * 0.5));
    }

    private static (string Name, double VramGb, bool IsDedicated) DetectBestGpu()
    {
        string bestName = "المعالج الرئيسي";
        double bestVramGb = 0;
        bool bestDedicated = false;

        try
        {
            const string gpuClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var root = Registry.LocalMachine.OpenSubKey(gpuClassKey);
            if (root is null) return (bestName, 0, false);

            foreach (string subName in root.GetSubKeyNames())
            {
                if (subName.Length != 4 || !int.TryParse(subName, out _)) continue;
                using var sub = root.OpenSubKey(subName);
                if (sub is null) continue;

                string desc = sub.GetValue("DriverDesc") as string
                           ?? sub.GetValue("HardwareInformation.AdapterString") as string
                           ?? string.Empty;
                if (string.IsNullOrWhiteSpace(desc)) continue;
                if (desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;

                ulong vramBytes = 0;
                object? qwMem = sub.GetValue("HardwareInformation.qwMemorySize");
                if (qwMem is long l && l > 0) vramBytes = (ulong)l;
                else if (qwMem is byte[] bytes && bytes.Length >= 8) vramBytes = BitConverter.ToUInt64(bytes, 0);
                else if (sub.GetValue("HardwareInformation.MemorySize") is int i && i > 0) vramBytes = (ulong)(uint)i;
                else if (sub.GetValue("HardwareInformation.MemorySize") is byte[] b4 && b4.Length >= 4) vramBytes = BitConverter.ToUInt32(b4, 0);

                double vramGb = vramBytes / (1024.0 * 1024.0 * 1024.0);
                bool dedicated = desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                              || desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                              || desc.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                              || desc.Contains("GTX", StringComparison.OrdinalIgnoreCase)
                              || desc.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
                              || desc.Contains("Arc", StringComparison.OrdinalIgnoreCase);

                if (vramGb > bestVramGb || (dedicated && !bestDedicated))
                {
                    bestName = desc.Trim();
                    bestVramGb = vramGb;
                    bestDedicated = dedicated;
                }
            }
        }
        catch { }

        return (bestName, bestVramGb, bestDedicated);
    }
}
