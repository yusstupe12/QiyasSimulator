using System.Diagnostics;
using System.Text;
using System.Text.Json;
using QiyasSimulator.Ingestion.Models;

namespace QiyasSimulator.Ingestion.Services;

public sealed class PythonVisionHealthInfo
{
    public bool Ok { get; init; }
    public string Engine { get; init; } = string.Empty;
    public string OcrLanguage { get; init; } = string.Empty;
    public int BadgeTemplates { get; init; }
    public int MathTemplates { get; init; }
    public int FontsLoaded { get; init; }
    public int InitMs { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}

/// <summary>
/// Manages the dedicated local Python Pixel-to-ASCII Vision + Arabic OCR engine
/// (tools/qiyas_vision/qiyas_vision.py) using a persistent UTF-8 JSON-lines worker
/// over stdin/stdout so multi-page PDF batches run at ~150-250ms per page with zero GPU.
/// </summary>
public sealed class PythonVisionClient : IDisposable
{
    private readonly SemaphoreSlim _workerLock = new(1, 1);
    private Process? _workerProcess;
    private string? _workerPythonPath;
    private string? _workerScriptPath;
    private bool _disposed;

    public string PythonExecutablePath { get; set; }
    public string ScriptPath { get; set; }

    public event EventHandler<string>? LogLineEmitted;

    public PythonVisionClient()
    {
        (PythonExecutablePath, ScriptPath) = DiscoverDefaultPaths();
    }

    public bool IsWorkerRunning => _workerProcess is { HasExited: false };

    public static (string PythonPath, string ScriptPath) DiscoverDefaultPaths()
    {
        string? script = FindVisionScript();
        string python = FindPythonExecutable(script);
        return (python, script ?? string.Empty);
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
        if (string.IsNullOrWhiteSpace(ScriptPath) || !File.Exists(ScriptPath))
        {
            return new PythonVisionHealthInfo
            {
                Ok = false,
                ErrorMessage = $"لم يتم العثور على أداة الرؤية Python في المسار: {ScriptPath}"
            };
        }

        try
        {
            var psi = CreateStartInfo(PythonExecutablePath, $"\"{ScriptPath}\" --check");
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new PythonVisionHealthInfo { Ok = false, ErrorMessage = "تعذّر تشغيل عملية Python." };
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
                return new PythonVisionHealthInfo { Ok = false, ErrorMessage = msg };
            }

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            bool ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            return new PythonVisionHealthInfo
            {
                Ok = ok,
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
                ErrorMessage = $"تعذّر تشغيل Python ({PythonExecutablePath}): {ex.Message}"
            };
        }
    }

    public async Task<TileExtractionOutcome> ExtractTileAsync(
        RasterizedTile tile,
        bool cleanWatermarks = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ScriptPath) || !File.Exists(ScriptPath))
        {
            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = false,
                ErrorMessage = $"لم يتم العثور على سكربت الرؤية: {ScriptPath}"
            };
        }

        await _workerLock.WaitAsync(ct);
        try
        {
            await EnsureWorkerStartedLockedAsync(ct);

            // Always feed the crisp 300 DPI MasterImagePath so color-space watermark removal & pixel glyph matching
            // operate at full resolution and diagram_bbox maps 1:1 to MasterImagePath!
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
                        ? "توقّف عامل Python Vision بشكل غير متوقع."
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

            // Emit compact telemetry line (mode, elapsed_ms, diagram flag) to Studio log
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

    private async Task EnsureWorkerStartedLockedAsync(CancellationToken ct)
    {
        bool configChanged =
            !string.Equals(_workerPythonPath, PythonExecutablePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_workerScriptPath, ScriptPath, StringComparison.OrdinalIgnoreCase);

        if (_workerProcess is { HasExited: false } && !configChanged)
            return;

        StopWorkerLocked();

        var psi = CreateStartInfo(PythonExecutablePath, $"\"{ScriptPath}\" --worker");
        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"تعذّر تشغيل Python من المسار: {PythonExecutablePath}");

        _workerProcess = proc;
        _workerPythonPath = PythonExecutablePath;
        _workerScriptPath = ScriptPath;

        // Wait for {"ready": true, ...} handshake
        string? readyLine = await proc.StandardOutput.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(readyLine))
        {
            string stderr = string.Empty;
            try { stderr = await proc.StandardError.ReadToEndAsync(ct); } catch { }
            StopWorkerLocked();
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(stderr)
                    ? "لم يستجب عامل Python Vision عند البدء."
                    : $"فشل تشغيل محرك الرؤية: {stderr.Trim()}");
        }

        LogLineEmitted?.Invoke(this, $"[Vision] تم تشغيل محرك الرؤية المحلي بنجاح ({Path.GetFileName(ScriptPath)}).");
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

    private static ProcessStartInfo CreateStartInfo(string pythonPath, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pythonPath,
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
