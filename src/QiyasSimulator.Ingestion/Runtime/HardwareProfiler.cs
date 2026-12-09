using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.Ingestion.Runtime;

public enum GemmaQualityTier
{
    /// <summary>Qwen3-VL-2B-Instruct UD-Q4_K_XL (1.05 GB + 0.76 GB vision = 1.8 GB total) — 2.5x-3.5x faster on budget laptops &amp; 2-4 GB GPUs.</summary>
    BudgetFast = 0,

    /// <summary>Gemma 4 E2B Unsloth Dynamic 3-bit XL (2.79 GB + 0.94 GB vision) — compact Gemma 4 tier.</summary>
    Economy = 1,

    /// <summary>Gemma 4 E2B Unsloth Dynamic 4-bit XL (3.04 GB + 0.94 GB vision) — best quality-to-size balance on mid-range GPUs.</summary>
    Balanced = 2,

    /// <summary>Gemma 4 E2B Q5_K_M (3.20 GB + 0.94 GB vision) — maximum crispness on 16GB+ RAM &amp; 8GB+ VRAM systems.</summary>
    HighAccuracy = 3
}

public sealed record DetectedGpuAdapter(
    string Name,
    uint VendorId,
    double DedicatedVramGb,
    double SharedSystemMemoryGb,
    bool IsDedicated,
    bool SupportsVulkan);

public sealed class HardwareProfile
{
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    public int LogicalCores { get; init; }
    public string GpuName { get; init; } = "المعالج الرئيسي (CPU)";
    public double EstimatedGpuVramGb { get; init; }
    public double EstimatedSharedGpuGb { get; init; }
    public bool HasDedicatedVulkanGpu { get; init; }
    public bool HasAnyVulkanGpu { get; init; }
    public IReadOnlyList<DetectedGpuAdapter> AllAdapters { get; init; } = [];
    public GemmaQualityTier RecommendedTier { get; init; }
    public int RecommendedContextTokens { get; init; }
    public int RecommendedCpuThreads { get; init; }
    public int RecommendedMaxImageEdgePx { get; init; }
    public bool UseGpuOffload { get; init; }

    public int GetRecommendedGpuLayersForTier(GemmaQualityTier tier)
    {
        if (!UseGpuOffload) return 0;

        bool isBudget2B = tier == GemmaQualityTier.BudgetFast;

        if (HasDedicatedVulkanGpu)
        {
            if (isBudget2B)
            {
                // Qwen3-VL 2B Q4 (~1.8 GB total) fits fully on 2.5GB+ GPUs, partial on 1.5-2.4GB GPUs
                if (EstimatedGpuVramGb >= 2.5) return 99;
                if (EstimatedGpuVramGb >= 1.5) return 20;
                return 10;
            }
            else
            {
                // Gemma 4 E2B (~3.8-4.1 GB total)
                if (EstimatedGpuVramGb >= 5.2) return 99;
                if (EstimatedGpuVramGb >= 3.5) return 24;
                if (EstimatedGpuVramGb >= 1.8) return 12;
                return 0;
            }
        }

        // Modern Vulkan integrated GPU (Intel Iris Xe / Arc / UHD, AMD Radeon Vega/6xxM/7xxM) using shared system RAM
        if (HasAnyVulkanGpu && EstimatedSharedGpuGb >= 3.5)
        {
            return isBudget2B ? 99 : (EstimatedSharedGpuGb >= 6.0 ? 28 : 16);
        }

        return 0;
    }

    public string SummaryArabic
    {
        get
        {
            string tierName = RecommendedTier switch
            {
                GemmaQualityTier.BudgetFast => "السريع للأجهزة الاقتصادية (Qwen3-VL 2B)",
                GemmaQualityTier.Economy => "الاقتصادي (Gemma 4 E2B)",
                GemmaQualityTier.HighAccuracy => "الدقة العالية (Gemma 4 E2B)",
                _ => "المتوازن (Gemma 4 E2B)"
            };

            string accel;
            if (HasDedicatedVulkanGpu && UseGpuOffload)
            {
                accel = $"بطاقة رسومية منفصلة ({GpuName} — {EstimatedGpuVramGb:F1} جيجابايت)";
            }
            else if (HasAnyVulkanGpu && UseGpuOffload)
            {
                accel = $"بطاقة رسومية مدمجة ({GpuName} — تسريع Vulkan)";
            }
            else
            {
                accel = "المعالج المركزي (CPU)";
            }

            return ArabicDigits.Convert(
                $"مواصفات جهازك: {TotalRamGb:F0} جيجابايت رام • {accel} • المقترح: {tierName}");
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

    // --- DirectX DXGI 1.1 COM Interop (exact hardware GPU enumeration on all Windows 10/11 laptops & desktops) ---

    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapterIndex, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DXGI_ADAPTER_DESC1 pDesc);

    public static HardwareProfile Detect()
    {
        var (totalRamGb, availRamGb) = ReadPhysicalMemoryGb();
        int cores = Math.Max(2, Environment.ProcessorCount);

        var adapters = EnumerateGpusViaDxgi();
        if (adapters.Count == 0)
            adapters = EnumerateGpusViaRegistryFallback(totalRamGb);

        // Pick strongest hardware adapter: prefer dedicated GPUs with >= 1.5 GB VRAM, otherwise best Vulkan iGPU
        DetectedGpuAdapter? best = adapters
            .OrderByDescending(a => a.IsDedicated ? 1 : 0)
            .ThenByDescending(a => a.DedicatedVramGb)
            .ThenByDescending(a => a.SupportsVulkan ? 1 : 0)
            .ThenByDescending(a => a.SharedSystemMemoryGb)
            .FirstOrDefault();

        string gpuName = best?.Name ?? "المعالج الرئيسي";
        double vramGb = best?.DedicatedVramGb ?? 0;
        double sharedGb = best?.SharedSystemMemoryGb ?? 0;
        bool hasDedicated = best?.IsDedicated == true;
        bool hasAnyVulkan = best?.SupportsVulkan == true;

        // Enable GPU offload on ANY dedicated GPU (>= 1.5 GB VRAM, including budget MX/GTX/Radeon/Arc)
        // OR any modern Vulkan-capable integrated GPU with >= 3.5 GB shared RAM (automatic CPU fallback exists if driver rejects Vulkan)
        bool useGpu = (hasDedicated && vramGb >= 1.5) || (hasAnyVulkan && sharedGb >= 3.5);

        // Hardware-conscious tier selection:
        // Recommend ultra-fast Qwen3-VL 2B (1.8 GB) on budget/low-VRAM/iGPU/CPU laptops so users never suffer 8 tok/s!
        GemmaQualityTier tier;
        int ctxTokens;
        int maxImageEdge;

        if (!hasDedicated || vramGb < 4.5 || totalRamGb < 12.0)
        {
            tier = GemmaQualityTier.BudgetFast;
            ctxTokens = totalRamGb < 10.0 ? 3072 : 4096;
            maxImageEdge = totalRamGb < 10.0 ? 1024 : 1152;
        }
        else if (totalRamGb >= 16.0 && vramGb >= 9.0)
        {
            tier = GemmaQualityTier.HighAccuracy;
            ctxTokens = 4096;
            maxImageEdge = 1280;
        }
        else
        {
            tier = GemmaQualityTier.Balanced;
            ctxTokens = 4096;
            maxImageEdge = 1280;
        }

        // Keep CPU threads responsive for Windows UI while maximizing throughput on CPU/hybrid runs
        int optimalThreads = Math.Clamp(cores >= 8 ? cores / 2 : Math.Max(2, cores - 1), 2, 8);

        return new HardwareProfile
        {
            TotalRamGb = Math.Round(totalRamGb, 1),
            AvailableRamGb = Math.Round(availRamGb, 1),
            LogicalCores = cores,
            GpuName = gpuName,
            EstimatedGpuVramGb = Math.Round(vramGb, 2),
            EstimatedSharedGpuGb = Math.Round(sharedGb, 1),
            HasDedicatedVulkanGpu = hasDedicated,
            HasAnyVulkanGpu = hasAnyVulkan,
            AllAdapters = adapters,
            RecommendedTier = tier,
            RecommendedContextTokens = ctxTokens,
            RecommendedCpuThreads = optimalThreads,
            RecommendedMaxImageEdgePx = maxImageEdge,
            UseGpuOffload = useGpu
        };
    }

    private static List<DetectedGpuAdapter> EnumerateGpusViaDxgi()
    {
        var results = new List<DetectedGpuAdapter>();
        IntPtr factoryPtr = IntPtr.Zero;
        try
        {
            Guid iid = IID_IDXGIFactory1;
            int hr = CreateDXGIFactory1(ref iid, out factoryPtr);
            if (hr != 0 || factoryPtr == IntPtr.Zero)
                return results;

            // IDXGIFactory1 vtable: IUnknown(0..2), IDXGIObject(3..6), IDXGIFactory(7..11), EnumAdapters1 = slot 12
            IntPtr factoryVtable = Marshal.ReadIntPtr(factoryPtr);
            var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                Marshal.ReadIntPtr(factoryVtable, 12 * IntPtr.Size));

            const double gb = 1024.0 * 1024.0 * 1024.0;

            for (uint idx = 0; idx < 16; idx++)
            {
                if (enumAdapters1(factoryPtr, idx, out IntPtr adapterPtr) != 0 || adapterPtr == IntPtr.Zero)
                    break;

                try
                {
                    // IDXGIAdapter1 vtable: IUnknown(0..2), IDXGIObject(3..6), IDXGIAdapter(7..9), GetDesc1 = slot 10
                    IntPtr adapterVtable = Marshal.ReadIntPtr(adapterPtr);
                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(adapterVtable, 10 * IntPtr.Size));

                    if (getDesc1(adapterPtr, out var desc) == 0)
                    {
                        bool isSoftware = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0
                                          || desc.VendorId == 0x1414; // Microsoft Basic Render Driver
                        if (isSoftware || string.IsNullOrWhiteSpace(desc.Description))
                            continue;

                        string name = desc.Description.Trim();
                        double dedGb = desc.DedicatedVideoMemory.ToUInt64() / gb;
                        double sharedGb = desc.SharedSystemMemory.ToUInt64() / gb;

                        bool isDedicated = ClassifyDedicatedGpu(name, desc.VendorId, dedGb);
                        bool supportsVulkan = isDedicated || ClassifyVulkanCapableIgpu(name, desc.VendorId);

                        results.Add(new DetectedGpuAdapter(name, desc.VendorId, dedGb, sharedGb, isDedicated, supportsVulkan));
                    }
                }
                finally
                {
                    Marshal.Release(adapterPtr);
                }
            }
        }
        catch
        {
            // Fall back cleanly to registry enumeration
        }
        finally
        {
            if (factoryPtr != IntPtr.Zero)
                Marshal.Release(factoryPtr);
        }

        return results;
    }

    private static List<DetectedGpuAdapter> EnumerateGpusViaRegistryFallback(double totalRamGb)
    {
        var results = new List<DetectedGpuAdapter>();
        try
        {
            const string gpuClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var root = Registry.LocalMachine.OpenSubKey(gpuClassKey);
            if (root is null) return results;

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
                uint vendorId = desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? 0x10DEu
                              : (desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) ? 0x1002u
                              : desc.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? 0x8086u : 0u;

                bool isDedicated = ClassifyDedicatedGpu(desc, vendorId, vramGb);
                bool supportsVulkan = isDedicated || ClassifyVulkanCapableIgpu(desc, vendorId);
                results.Add(new DetectedGpuAdapter(desc.Trim(), vendorId, vramGb, totalRamGb * 0.5, isDedicated, supportsVulkan));
            }
        }
        catch { }

        return results;
    }

    private static bool ClassifyDedicatedGpu(string name, uint vendorId, double dedicatedVramGb)
    {
        // Any NVIDIA GPU (GeForce, MX150..MX550, GTX, RTX, Quadro, T500, etc.) is discrete
        if (vendorId == 0x10DE || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return true;

        // Any discrete AMD or Intel Arc GPU with >= 1.5 GB dedicated VRAM
        if (dedicatedVramGb >= 1.5)
            return true;

        if (name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon R7 M", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon R9", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon 530", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon 540", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arc A", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arc B", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool ClassifyVulkanCapableIgpu(string name, uint vendorId)
    {
        // Modern AMD integrated Radeon / Vega / 610M..890M & Intel Iris Xe / Arc / UHD all support Vulkan
        if (vendorId == 0x1002 && name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return true;

        if (vendorId == 0x8086 &&
            (name.Contains("Iris", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Arc", StringComparison.OrdinalIgnoreCase)
             || name.Contains("UHD", StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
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
}
