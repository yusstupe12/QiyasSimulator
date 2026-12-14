using System.Diagnostics;
using System.Text;
using System.Text.Json;
using QiyasSimulator.Ingestion.Models;

namespace QiyasSimulator.Ingestion.Services;

public sealed class PythonVisionHealthInfo
{
    public bool Ok { get; init; }
    public bool IsEmbeddedExecutable { get; init; }
    public string ActiveModeArabic { get; init; } = string.Empty;
    public string Engine { get; init; } = string.Empty;
    public string OcrLanguage { get; init; } = string.Empty;
    public int BadgeTemplates { get; init; }
    public int MathTemplates { get; init; }
    public int FontsLoaded { get; init; }
    public int InitMs { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}

/// <summary>
/// Manages the integrated Qiyas Vision Engine (Pixel-to-ASCII/Glyph + WinRT ar-SA OCR).
/// Runs silently in-process via a persistent UTF-8 JSON-lines worker:
///   1. Priority 1 (Zero-Setup Embedded): bundled native `qiyas_vision.exe` (no Python install or .bat required).
///   2. Priority 2 (Dev / Local Fallback): `tools/qiyas_vision/.venv/Scripts/python.exe` + `qiyas_vision.py`.
///   3. Priority 3: system `python` on PATH + `qiyas_vision.py`.
/// Performs live re-discovery on every health check and extraction so newly installed environments are
/// picked up immediately without restarting the application.
/// </summary>
public sealed class PythonVisionClient : IDisposable
{
    private readonly SemaphoreSlim _workerLock = new(1, 1);
    private Process? _workerProcess;
    private string? _workerFileName;
    private string? _workerArgPrefix;
    private bool _disposed;

    public string BundledExecutablePath { get; set; } = string.Empty;
    public string PythonExecutablePath { get; set; } = string.Empty;
    public string ScriptPath { get; set; } = string.Empty;

    public event EventHandler<string>? LogLineEmitted;

    public PythonVisionClient()
    {
        RefreshDiscovery(forceRediscover: true);
    }

    public bool IsWorkerRunning => _workerProcess is { HasExited: false };

    public bool UsesEmbeddedExecutable =>
        !string.IsNullOrWhiteSpace(BundledExecutablePath) && File.Exists(BundledExecutablePath);

    public string ActiveModeArabic => UsesEmbeddedExecutable
        ? "محرك مدمج مستقل (qiyas_vision.exe — بدون تثبيت Python)"
        : (!string.IsNullOrWhiteSpace(PythonExecutablePath) &&
           PythonExecutablePath.Contains(".venv", StringComparison.OrdinalIgnoreCase) &&
           File.Exists(PythonExecutablePath))
            ? "بيئة Python المحلية (.venv)"
            : "محرك Python على النظام";

    /// <summary>
    /// Live re-discovers the best available Vision runtime on disk (bundled native exe -> .venv python -> system python).
    /// Eliminates any need to restart Studio if the vision runtime or venv is added while the app is open.
    /// </summary>
    public void RefreshDiscovery(bool forceRediscover = false)
    {
        string? discoveredExe = FindBundledVisionExecutable();
        string? discoveredScript = FindVisionScript();
        string discoveredPython = FindPythonExecutable(discoveredScript);

        if (forceRediscover || string.IsNullOrWhiteSpace(BundledExecutablePath) || !File.Exists(BundledExecutablePath))
        {
            if (!string.IsNullOrWhiteSpace(discoveredExe))
                BundledExecutablePath = discoveredExe;
        }

        if (forceRediscover || string.IsNullOrWhiteSpace(ScriptPath) || !File.Exists(ScriptPath))
        {
            if (!string.IsNullOrWhiteSpace(discoveredScript))
                ScriptPath = discoveredScript;
        }

        // Upgrade stale "python" default to a newly created .venv\Scripts\python.exe automatically!
        bool currentPythonMissing =
            string.IsNullOrWhiteSpace(PythonExecutablePath) ||
            string.Equals(PythonExecutablePath.Trim(), "python", StringComparison.OrdinalIgnoreCase) ||
            (Path.IsPathRooted(PythonExecutablePath) && !File.Exists(PythonExecutablePath));

        if (forceRediscover || currentPythonMissing)
        {
            PythonExecutablePath = discoveredPython;
        }
    }

    private (string FileName, string ArgPrefix, bool IsEmbedded) ResolveLaunchTarget()
    {
        RefreshDiscovery(forceRediscover: false);

        if (UsesEmbeddedExecutable)
            return (BundledExecutablePath, string.Empty, true);

        if (!string.IsNullOrWhiteSpace(ScriptPath) && File.Exists(ScriptPath))
        {
            string py = string.IsNullOrWhiteSpace(PythonExecutablePath) ? "python" : PythonExecutablePath.Trim();
            return (py, $"\"{ScriptPath}\" ", false);
        }

        return (string.Empty, string.Empty, false);
    }

    private static string? FindBundledVisionExecutable()
    {
        string[] probeRoots =
        [
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        ];

        string[] relativeCandidates =
        [
            Path.Combine("vision", "qiyas_vision.exe"),
            Path.Combine("qiyas_vision", "qiyas_vision.exe"),
            Path.Combine("tools", "qiyas_vision", "qiyas_vision.exe"),
            Path.Combine("tools", "qiyas_vision", "dist", "qiyas_vision", "qiyas_vision.exe")
        ];

        foreach (string root in probeRoots)
        {
            var dir = new DirectoryInfo(root);
            for (int depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            {
                foreach (string rel in relativeCandidates)
                {
                    string candidate = Path.Combine(dir.FullName, rel);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }

        return null;
    }

    private static string? FindVisionScript()
    {
        string[] probeRoots =
        [
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        ];

        foreach (string root in probeRoots)
        {
            var dir = new DirectoryInfo(root);
            for (int depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "tools", "qiyas_vision", "qiyas_vision.py");
                if (File.Exists(candidate))
                    return candidate;

                string flatCandidate = Path.Combine(dir.FullName, "qiyas_vision", "qiyas_vision.py");
                if (File.Exists(flatCandidate))
                    return flatCandidate;
            }
        }

        return null;
    }

    private static string FindPythonExecutable(string? scriptPath)
    {
        if (!string.IsNullOrWhiteSpace(scriptPath))
        {
            string? scriptDir = Path.GetDirectoryName(scriptPath);
            if (!string.IsNullOrWhiteSpace(scriptDir))
            {
                string venvPython = Path.Combine(scriptDir, ".venv", "Scripts", "python.exe");
                if (File.Exists(venvPython))
                    return venvPython;
            }
        }

        return "python";
    }

    public async Task<PythonVisionHealthInfo> CheckHealthAsync(CancellationToken ct = default)
    {
        RefreshDiscovery(forceRediscover: false);
        var (fileName, argPrefix, isEmbedded) = ResolveLaunchTarget();

        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new PythonVisionHealthInfo
            {
                Ok = false,
                ErrorMessage = "لم يتم العثور على محرك الرؤية المدمج (qiyas_vision.exe أو tools\\qiyas_vision\\qiyas_vision.py)."
            };
        }

        try
        {
            var psi = CreateStartInfo(fileName, $"{argPrefix}--check");
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new PythonVisionHealthInfo { Ok = false, ErrorMessage = "تعذّر تشغيل عملية محرك الرؤية." };
            }

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            string stdout = (await stdoutTask).Trim();
            string stderr = (await stderrTask).Trim();

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                string msg = string.IsNullOrWhiteSpace(stderr)
                    ? $"فشل فحص محرك الرؤية (رمز الخروج {proc.ExitCode})."
                    : stderr.Split('\n').Last().Trim();
                return new PythonVisionHealthInfo
                {
                    Ok = false,
                    IsEmbeddedExecutable = isEmbedded,
                    ActiveModeArabic = ActiveModeArabic,
                    ErrorMessage = msg
                };
            }

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            bool ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            return new PythonVisionHealthInfo
            {
                Ok = ok,
                IsEmbeddedExecutable = isEmbedded,
                ActiveModeArabic = ActiveModeArabic,
                Engine = root.TryGetProperty("engine", out var engEl) ? engEl.GetString() ?? string.Empty : string.Empty,
                OcrLanguage = root.TryGetProperty("ocr_language", out var langEl) ? langEl.GetString() ?? string.Empty : string.Empty,
                BadgeTemplates = root.TryGetProperty("badge_templates", out var bEl) ? bEl.GetInt32() : 0,
                MathTemplates = root.TryGetProperty("math_templates", out var mEl) ? mEl.GetInt32() : 0,
                FontsLoaded = root.TryGetProperty("fonts_loaded", out var fEl) ? fEl.GetInt32() : 0,
                InitMs = root.TryGetProperty("init_ms", out var tEl) ? tEl.GetInt32() : 0
            };
        }
        catch (Exception ex)
        {
            return new PythonVisionHealthInfo
            {
                Ok = false,
                IsEmbeddedExecutable = isEmbedded,
                ActiveModeArabic = ActiveModeArabic,
                ErrorMessage = $"تعذّر تشغيل محرك الرؤية ({Path.GetFileName(fileName)}): {ex.Message}"
            };
        }
    }

    public async Task<TileExtractionOutcome> ExtractTileAsync(
        RasterizedTile tile,
        bool cleanWatermarks = true,
        CancellationToken ct = default)
    {
        var (fileName, argPrefix, _) = ResolveLaunchTarget();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = false,
                ErrorMessage = "لم يتم العثور على محرك الرؤية المدمج (qiyas_vision.exe أو qiyas_vision.py)."
            };
        }

        await _workerLock.WaitAsync(ct);
        try
        {
            await EnsureWorkerStartedLockedAsync(fileName, argPrefix, ct);

            // Feed the crisp 300 DPI MasterImagePath so color-space watermark removal & pixel glyph matching
            // operate at full clarity and diagram_bbox maps 1:1 to MasterImagePath!
            string imagePath = File.Exists(tile.MasterImagePath) ? tile.MasterImagePath : tile.InferenceImagePath;
            string reqJson = JsonSerializer.Serialize(new
            {
                image_path = imagePath,
                clean_watermarks = cleanWatermarks
            });

            await _workerProcess!.StandardInput.WriteLineAsync(reqJson.AsMemory(), ct);
            await _workerProcess.StandardInput.FlushAsync(ct);

            string? respLine = await _workerProcess.StandardOutput.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(respLine))
            {
                string errTail = string.Empty;
                try { errTail = await _workerProcess.StandardError.ReadToEndAsync(ct); } catch { }
                StopWorkerLocked();
                return new TileExtractionOutcome
                {
                    Tile = tile,
                    Succeeded = false,
                    ErrorMessage = string.IsNullOrWhiteSpace(errTail)
                        ? "توقّف محرك الرؤية بشكل غير متوقع."
                        : $"خطأ من محرك الرؤية: {errTail.Trim()}"
                };
            }

            using var wrapperDoc = JsonDocument.Parse(respLine);
            var root = wrapperDoc.RootElement;
            bool ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            if (!ok)
            {
                string err = root.TryGetProperty("error", out var errEl)
                    ? errEl.GetString() ?? "خطأ غير معروف في محرك الرؤية"
                    : "خطأ غير معروف في محرك الرؤية";
                return new TileExtractionOutcome
                {
                    Tile = tile,
                    Succeeded = false,
                    ErrorMessage = err,
                    RawResponse = respLine
                };
            }

            string resultRaw = root.GetProperty("result").GetRawText();

            if (root.GetProperty("result").TryGetProperty("vision_meta", out var metaEl))
            {
                string mode = metaEl.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "" : "";
                int ms = metaEl.TryGetProperty("elapsed_ms", out var msEl) ? msEl.GetInt32() : 0;
                bool hasDiag = metaEl.TryGetProperty("has_diagram", out var dEl) && dEl.GetBoolean();
                LogLineEmitted?.Invoke(this, $"[Vision] {tile.ColumnLabel}: {mode} ({ms}ms){(hasDiag ? " + رسم بياني" : "")}");
            }

            if (JsonLatexSanitizer.TryDeserialize(resultRaw, out var parsed, out var parseErr) && parsed is not null)
            {
                return new TileExtractionOutcome
                {
                    Tile = tile,
                    Succeeded = true,
                    Retried = false,
                    RawResponse = resultRaw,
                    ParsedResult = parsed
                };
            }

            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = false,
                ErrorMessage = parseErr ?? "تعذّر قراءة مخرجات JSON من محرك الرؤية.",
                RawResponse = resultRaw
            };
        }
        catch (OperationCanceledException)
        {
            StopWorkerLocked();
            throw;
        }
        catch (Exception ex)
        {
            StopWorkerLocked();
            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = false,
                ErrorMessage = $"استثناء في محرك الرؤية: {ex.Message}"
            };
        }
        finally
        {
            _workerLock.Release();
        }
    }

    public void StopWorker()
    {
        if (_disposed) return;
        _workerLock.Wait();
        try
        {
            StopWorkerLocked();
        }
        finally
        {
            _workerLock.Release();
        }
    }

    private async Task EnsureWorkerStartedLockedAsync(string fileName, string argPrefix, CancellationToken ct)
    {
        bool configChanged =
            !string.Equals(_workerFileName, fileName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_workerArgPrefix, argPrefix, StringComparison.OrdinalIgnoreCase);

        if (_workerProcess is { HasExited: false } && !configChanged)
            return;

        StopWorkerLocked();

        var psi = CreateStartInfo(fileName, $"{argPrefix}--worker");
        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"تعذّر تشغيل محرك الرؤية من: {fileName}");

        _workerProcess = proc;
        _workerFileName = fileName;
        _workerArgPrefix = argPrefix;

        string? readyLine = await proc.StandardOutput.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(readyLine))
        {
            string stderr = string.Empty;
            try { stderr = await proc.StandardError.ReadToEndAsync(ct); } catch { }
            StopWorkerLocked();
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(stderr)
                    ? "لم يستجب محرك الرؤية عند البدء."
                    : $"فشل تشغيل محرك الرؤية: {stderr.Trim()}");
        }

        LogLineEmitted?.Invoke(this, $"[Vision] يعمل الآن عبر: {ActiveModeArabic}");
    }

    private void StopWorkerLocked()
    {
        if (_workerProcess is null) return;
        try
        {
            if (!_workerProcess.HasExited)
            {
                try
                {
                    _workerProcess.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                    _workerProcess.StandardInput.Flush();
                    _workerProcess.WaitForExit(400);
                }
                catch { }

                if (!_workerProcess.HasExited)
                    _workerProcess.Kill(entireProcessTree: true);
            }
        }
        catch { }
        finally
        {
            _workerProcess.Dispose();
            _workerProcess = null;
        }
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        return psi;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWorker();
        _workerLock.Dispose();
    }
}
