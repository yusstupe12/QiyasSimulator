using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Utilities;
using QiyasSimulator.Ingestion.Models;

namespace QiyasSimulator.Ingestion.Runtime;

public sealed class RuntimeSetupProgress
{
    public string StageArabic { get; init; } = string.Empty;
    public double Percent { get; init; }
    public bool IsIndeterminate { get; init; }
}

[SupportedOSPlatform("windows")]
public sealed class EmbeddedGemmaRuntime : IDisposable
{
    private readonly IDataPathProvider _paths;
    private readonly HttpClient _downloadClient;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private Process? _serverProcess;
    private int _activePort;
    private GemmaQualityTier? _activeTier;
    private string _activeBaseUrl = string.Empty;
    private string _activeModelId = "gemma-4-E2B-it";

    public EmbeddedGemmaRuntime(IDataPathProvider paths)
    {
        _paths = paths;
        Hardware = HardwareProfiler.Detect();

        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        _downloadClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _downloadClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("QiyasSimulator", "1.0"));

        LocalAiRoot = Path.Combine(_paths.DataRootDirectory, "LocalAI");
        BinDirectory = Path.Combine(LocalAiRoot, "bin");
        ModelsDirectory = Path.Combine(LocalAiRoot, "models");
        Directory.CreateDirectory(BinDirectory);
        Directory.CreateDirectory(ModelsDirectory);
    }

    public HardwareProfile Hardware { get; }
    public string LocalAiRoot { get; }
    public string BinDirectory { get; }
    public string ModelsDirectory { get; }

    public bool IsRunning =>
        (_serverProcess is not null && !_serverProcess.HasExited) ||
        !string.IsNullOrEmpty(_activeBaseUrl);

    public string ActiveBaseUrl => _activeBaseUrl;
    public string ActiveModelId => _activeModelId;
    public GemmaQualityTier? ActiveTier => _activeTier;

    public event EventHandler<string>? LogLineEmitted;

    public string ResolveLlamaServerPath()
    {
        // 1) Pre-bundled engine inside Release package (_CommonRedist or LocalAI beside app or parent root)
        string[] candidateDirs =
        [
            Path.Combine(AppContext.BaseDirectory, "LocalAI", "bin"),
            Path.Combine(AppContext.BaseDirectory, "_CommonRedist", "LocalAI", "bin"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "_CommonRedist", "LocalAI", "bin")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "_CommonRedist", "LocalAI", "bin")),
            BinDirectory
        ];

        foreach (string dir in candidateDirs)
        {
            string direct = Path.Combine(dir, "llama-server.exe");
            if (File.Exists(direct)) return direct;

            if (Directory.Exists(dir))
            {
                var found = Directory.GetFiles(dir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(found)) return found;
            }
        }

        return Path.Combine(BinDirectory, "llama-server.exe");
    }

    public string ResolveModelPath(GemmaModelSpec spec)
    {
        string[] candidateDirs =
        [
            Path.Combine(AppContext.BaseDirectory, "LocalAI", "models"),
            Path.Combine(AppContext.BaseDirectory, "_CommonRedist", "LocalAI", "models"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "_CommonRedist", "LocalAI", "models"))
        ];
        foreach (string dir in candidateDirs)
        {
            string p = Path.Combine(dir, spec.ModelFileName);
            if (File.Exists(p)) return p;
        }
        return Path.Combine(ModelsDirectory, spec.ModelFileName);
    }

    public string ResolveMmprojPath(GemmaModelSpec spec)
    {
        string[] candidateDirs =
        [
            Path.Combine(AppContext.BaseDirectory, "LocalAI", "models"),
            Path.Combine(AppContext.BaseDirectory, "_CommonRedist", "LocalAI", "models"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "_CommonRedist", "LocalAI", "models"))
        ];
        foreach (string dir in candidateDirs)
        {
            string p = Path.Combine(dir, spec.MmprojFileName);
            if (File.Exists(p)) return p;
        }
        return Path.Combine(ModelsDirectory, spec.MmprojFileName);
    }

    public bool IsTierReadyOnDisk(GemmaQualityTier tier)
    {
        var spec = GemmaModelCatalog.GetSpec(tier);
        return File.Exists(ResolveLlamaServerPath())
            && IsValidCompleteFile(ResolveModelPath(spec), spec.ModelSizeMb)
            && IsValidCompleteFile(ResolveMmprojPath(spec), spec.MmprojSizeMb);
    }

    public GemmaQualityTier? DetectAnyDownloadedTier()
    {
        foreach (var spec in GemmaModelCatalog.AllTiers)
        {
            if (IsTierReadyOnDisk(spec.Tier))
                return spec.Tier;
        }
        return null;
    }

    /// <summary>
    /// One-click zero-knowledge setup &amp; launch:
    /// 1) Reuses running local Ollama gemma4:e2b if already active,
    /// 2) Otherwise downloads tiny llama-server.exe (25-37 MB) + hardware-matched Gemma 4 E2B GGUF + mmproj with resumable downloads,
    /// 3) Starts llama-server silently on loopback with memory-safe KV cache flags &amp; automatic CPU fallback.
    /// </summary>
    public async Task<VlmSettings> EnsureReadyAndStartAsync(
        GemmaQualityTier tier,
        IProgress<RuntimeSetupProgress>? progress = null,
        CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            // Already running this tier cleanly?
            if (_serverProcess is not null && !_serverProcess.HasExited && _activeTier == tier && await IsHealthOkAsync(_activePort, ct))
            {
                return BuildActiveVlmSettings();
            }

            // If user already has Ollama running with gemma4:e2b locally, reuse it instantly!
            var ollamaReady = await TryDetectRunningOllamaGemmaAsync(ct);
            if (ollamaReady is not null)
            {
                _activeBaseUrl = "http://localhost:11434/v1";
                _activeModelId = ollamaReady;
                _activeTier = tier;
                EmitLog($"تم اكتشاف نموذج {ollamaReady} يعمل محلياً عبر Ollama — جاهز فوراً.");
                progress?.Report(new RuntimeSetupProgress { StageArabic = "تم الاتصال بالنموذج المحلي الجاهز ✓", Percent = 100 });
                return BuildActiveVlmSettings();
            }

            StopInternal();

            var spec = GemmaModelCatalog.GetSpec(tier);

            // Step 1: Ensure llama-server.exe engine binary (uses pre-bundled _CommonRedist\LocalAI\bin automatically!)
            string serverExe = ResolveLlamaServerPath();
            if (!File.Exists(serverExe))
            {
                // Always prefer Vulkan build when any Vulkan GPU (discrete OR integrated) exists; it also supports pure CPU!
                await DownloadAndExtractLlamaServerAsync(Hardware.HasAnyVulkanGpu || Hardware.UseGpuOffload, progress, ct);
                serverExe = ResolveLlamaServerPath();
                if (!File.Exists(serverExe))
                    throw new InvalidOperationException("تعذّر العثور على ملف المحرك بعد فك الضغط.");
            }

            // Step 2: Ensure Vision Projector (mmproj-F16.gguf)
            string mmprojPath = ResolveMmprojPath(spec);
            if (!IsValidCompleteFile(mmprojPath, spec.MmprojSizeMb))
            {
                await DownloadFileResumableAsync(
                    spec.MmprojDownloadUrl,
                    mmprojPath,
                    "تنزيل وحدة الرؤية البصرية للنموذج",
                    progress,
                    ct);
            }

            // Step 3: Ensure Model GGUF weights
            string modelPath = ResolveModelPath(spec);
            if (!IsValidCompleteFile(modelPath, spec.ModelSizeMb))
            {
                await DownloadFileResumableAsync(
                    spec.ModelDownloadUrl,
                    modelPath,
                    $"تنزيل النموذج المحلي ({spec.DisplayNameArabic.Split('—')[0].Trim()})",
                    progress,
                    ct);
            }

            // Step 4: Start llama-server silently with smart hardware-matched GPU layer offload + automatic safe fallback
            int targetGpuLayers = Hardware.GetRecommendedGpuLayersForTier(tier);
            progress?.Report(new RuntimeSetupProgress
            {
                StageArabic = targetGpuLayers > 0
                    ? "جارٍ تشغيل محرك الذكاء الاصطناعي مع تسريع البطاقة الرسومية (Vulkan)..."
                    : "جارٍ تشغيل محرك الذكاء الاصطناعي محلياً على المعالج...",
                Percent = 95,
                IsIndeterminate = true
            });

            bool started = await LaunchLlamaServerAsync(serverExe, modelPath, mmprojPath, gpuLayers: targetGpuLayers, ct);

            // If full GPU offload failed (e.g., tight VRAM), try conservative partial offload before falling back to CPU
            if (!started && targetGpuLayers > 12)
            {
                EmitLog("تعذّر التحميل الكامل على البطاقة الرسومية — جارٍ تجربة التسريع الجزئي...");
                started = await LaunchLlamaServerAsync(serverExe, modelPath, mmprojPath, gpuLayers: 12, ct);
            }

            // Automatic safe CPU fallback if Vulkan driver rejected GPU offload
            if (!started && targetGpuLayers > 0)
            {
                EmitLog("تعذّر التشغيل ببطاقة الرسوميات — جارٍ التحويل التلقائي للوضع الآمن على المعالج (CPU)...");
                progress?.Report(new RuntimeSetupProgress
                {
                    StageArabic = "جارٍ التشغيل في الوضع الآمن على المعالج...",
                    Percent = 96,
                    IsIndeterminate = true
                });
                started = await LaunchLlamaServerAsync(serverExe, modelPath, mmprojPath, gpuLayers: 0, ct);
            }

            if (!started)
                throw new InvalidOperationException("تعذّر تشغيل المحرك المحلي. تأكد من تثبيت حزمة Visual C++ من مجلد _CommonRedist وتوفر ذاكرة كافية.");

            _activeTier = tier;
            _activeBaseUrl = $"http://127.0.0.1:{_activePort}/v1";
            _activeModelId = Path.GetFileNameWithoutExtension(modelPath);

            progress?.Report(new RuntimeSetupProgress { StageArabic = "محرك الذكاء الاصطناعي المحلي جاهز للعمل ✓", Percent = 100 });
            EmitLog($"✓ المحرك المحلي ({_activeModelId}) يعمل الآن على {_activeBaseUrl}");
            return BuildActiveVlmSettings();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public VlmSettings BuildActiveVlmSettings() => new()
    {
        BaseUrl = string.IsNullOrEmpty(_activeBaseUrl) ? "http://127.0.0.1:18421/v1" : _activeBaseUrl,
        Model = _activeModelId,
        UseStrictJsonSchema = true,
        DisableThinking = true,
        ImageDetail = "high",
        MaxInferenceLongestEdgePx = Hardware.RecommendedMaxImageEdgePx,
        LayoutMode = PageLayoutMode.AutoSmartCrop,
        CleanFaintWatermarks = true,
        TimeoutSeconds = 240
    };

    private async Task<bool> LaunchLlamaServerAsync(
        string serverExe,
        string modelPath,
        string mmprojPath,
        int gpuLayers,
        CancellationToken ct)
    {
        StopInternal();

        _activePort = FindFreeLoopbackPort(18421);

        // Hardware-conscious flags:
        // - --parallel 1: single slot avoids multiplying KV cache across unused slots
        // - --ctx-size 3072/4096: keeps RAM/VRAM footprint minimal on budget laptops
        // - --cache-type-k q8_0 --cache-type-v q8_0: cuts KV cache memory nearly in half
        // - --no-mmproj-offload when gpuLayers==0 so vision encoder never touches broken GPU drivers in CPU mode
        string mmprojFlag = gpuLayers <= 0 ? " --no-mmproj-offload" : string.Empty;
        string args =
            $"-m \"{modelPath}\" --mmproj \"{mmprojPath}\"{mmprojFlag} " +
            $"--host 127.0.0.1 --port {_activePort} " +
            $"--ctx-size {Hardware.RecommendedContextTokens} " +
            $"--parallel 1 --batch-size 512 " +
            $"--cache-type-k q8_0 --cache-type-v q8_0 " +
            $"--threads {Hardware.RecommendedCpuThreads} " +
            $"--n-gpu-layers {gpuLayers} --flash-attn auto --no-webui";

        EmitLog($"تشغيل المحرك: llama-server --port {_activePort} --ctx-size {Hardware.RecommendedContextTokens} --n-gpu-layers {gpuLayers} --threads {Hardware.RecommendedCpuThreads}");

        var psi = new ProcessStartInfo
        {
            FileName = serverExe,
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) EmitLog($"[engine] {e.Data}"); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) EmitLog($"[engine] {e.Data}"); };

        if (!proc.Start())
            return false;

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        _serverProcess = proc;

        // Wait up to 90 seconds for model load & health check == 200
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                EmitLog($"توقف المحرك مبكراً برمز خروج {proc.ExitCode}.");
                return false;
            }

            if (await IsHealthOkAsync(_activePort, ct))
                return true;

            await Task.Delay(600, ct);
        }

        StopInternal();
        return false;
    }

    private async Task DownloadAndExtractLlamaServerAsync(
        bool preferVulkan,
        IProgress<RuntimeSetupProgress>? progress,
        CancellationToken ct)
    {
        string downloadUrl = await ResolveLatestLlamaZipUrlAsync(preferVulkan, ct);
        string zipPath = Path.Combine(LocalAiRoot, "llama_runtime.zip");

        await DownloadFileResumableAsync(
            downloadUrl,
            zipPath,
            preferVulkan ? "تنزيل محرك التشغيل المسرّع (Vulkan)" : "تنزيل محرك التشغيل المحلي",
            progress,
            ct);

        progress?.Report(new RuntimeSetupProgress
        {
            StageArabic = "جارٍ فك ضغط محرك التشغيل...",
            Percent = 99,
            IsIndeterminate = true
        });

        // Clean bin dir and extract fresh
        if (Directory.Exists(BinDirectory))
        {
            foreach (string f in Directory.GetFiles(BinDirectory))
            {
                try { File.Delete(f); } catch { }
            }
        }
        Directory.CreateDirectory(BinDirectory);
        ZipFile.ExtractToDirectory(zipPath, BinDirectory, overwriteFiles: true);
        try { File.Delete(zipPath); } catch { }
    }

    private async Task<string> ResolveLatestLlamaZipUrlAsync(bool preferVulkan, CancellationToken ct)
    {
        string pattern = preferVulkan ? "win-vulkan-x64.zip" : "win-cpu-x64.zip";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using var resp = await _downloadClient.GetAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=8", cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(json);
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    if (!rel.TryGetProperty("assets", out var assets)) continue;
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string? name = asset.GetProperty("name").GetString();
                        string? url = asset.GetProperty("browser_download_url").GetString();
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(url) &&
                            name.EndsWith(pattern, StringComparison.OrdinalIgnoreCase))
                        {
                            EmitLog($"تم تحديد أحدث إصدار محرك: {name}");
                            return url;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to verified pinned build URL
        }

        return preferVulkan ? GemmaModelCatalog.FallbackLlamaVulkanZipUrl : GemmaModelCatalog.FallbackLlamaCpuZipUrl;
    }

    private async Task DownloadFileResumableAsync(
        string url,
        string destinationPath,
        string stageLabelArabic,
        IProgress<RuntimeSetupProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string partPath = destinationPath + ".part";
        long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existingBytes > 0)
            req.Headers.Range = new RangeHeaderValue(existingBytes, null);

        EmitLog($"{stageLabelArabic} — الاتصال بالمصدر...");
        using var resp = await _downloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
        {
            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            File.Move(partPath, destinationPath);
            return;
        }

        resp.EnsureSuccessStatusCode();

        bool resumed = resp.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
        if (!resumed) existingBytes = 0;

        long? contentLength = resp.Content.Headers.ContentLength;
        long totalBytes = contentLength.HasValue ? existingBytes + contentLength.Value : -1;

        await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct))
        await using (var fileStream = new FileStream(partPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, useAsync: true))
        {
            byte[] buffer = new byte[1024 * 128];
            long downloaded = existingBytes;
            var lastReport = DateTime.UtcNow;

            while (true)
            {
                int read = await remoteStream.ReadAsync(buffer, ct);
                if (read == 0) break;

                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                downloaded += read;

                var now = DateTime.UtcNow;
                if ((now - lastReport).TotalMilliseconds >= 200)
                {
                    lastReport = now;
                    ReportDownloadProgress(stageLabelArabic, downloaded, totalBytes, progress);
                }
            }

            ReportDownloadProgress(stageLabelArabic, downloaded, totalBytes, progress);
        }

        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        File.Move(partPath, destinationPath);
        EmitLog($"✓ اكتمل: {Path.GetFileName(destinationPath)}");
    }

    private static void ReportDownloadProgress(
        string label,
        long downloaded,
        long totalBytes,
        IProgress<RuntimeSetupProgress>? progress)
    {
        if (progress is null) return;
        double dlMb = downloaded / (1024.0 * 1024.0);
        if (totalBytes > 0)
        {
            double totMb = totalBytes / (1024.0 * 1024.0);
            double pct = Math.Clamp(100.0 * downloaded / totalBytes, 0, 100);
            progress.Report(new RuntimeSetupProgress
            {
                StageArabic = ArabicDigits.Convert($"{label}: {dlMb:F0} / {totMb:F0} ميجابايت ({pct:F0}٪)"),
                Percent = pct,
                IsIndeterminate = false
            });
        }
        else
        {
            progress.Report(new RuntimeSetupProgress
            {
                StageArabic = ArabicDigits.Convert($"{label}: {dlMb:F0} ميجابايت..."),
                Percent = 0,
                IsIndeterminate = true
            });
        }
    }

    private async Task<string?> TryDetectRunningOllamaGemmaAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            using var resp = await _downloadClient.GetAsync("http://localhost:11434/v1/models", cts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            string body = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var arr)) return null;

            foreach (var item in arr.EnumerateArray())
            {
                string? id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (!string.IsNullOrEmpty(id) &&
                    id.Contains("gemma4", StringComparison.OrdinalIgnoreCase) &&
                    id.Contains("e2b", StringComparison.OrdinalIgnoreCase))
                {
                    return id;
                }
            }
        }
        catch { }

        return null;
    }

    private async Task<bool> IsHealthOkAsync(int port, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            using var resp = await _downloadClient.GetAsync($"http://127.0.0.1:{port}/health", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidCompleteFile(string path, double expectedSizeMb)
    {
        if (!File.Exists(path)) return false;
        long bytes = new FileInfo(path).Length;
        // Must be at least 85% of catalog MB size to ensure not an incomplete/HTML error stub
        return bytes >= (long)(expectedSizeMb * 0.85 * 1024 * 1024);
    }

    private static int FindFreeLoopbackPort(int preferred)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, preferred);
            listener.Start();
            listener.Stop();
            return preferred;
        }
        catch
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }

    public void Stop()
    {
        _lifecycleLock.Wait();
        try
        {
            StopInternal();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void StopInternal()
    {
        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                    _serverProcess.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }
        _activeBaseUrl = string.Empty;
        _activeTier = null;
    }

    private void EmitLog(string line) => LogLineEmitted?.Invoke(this, line);

    public void Dispose()
    {
        StopInternal();
        _downloadClient.Dispose();
        _lifecycleLock.Dispose();
    }
}
