using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using QiyasSimulator.Ingestion.Models;

namespace QiyasSimulator.Ingestion.Services;

/// <summary>
/// OpenAI-compatible Vision-Language Model client specifically tuned for ultra-small (&lt;= 2B)
/// local VLMs defaulting to Google Gemma 4 E2B (Ollama gemma4:e2b / llama.cpp / LM Studio).
/// Engineered for real Saudi Qiyas bank PDFs (Al-Monsef, Al-Muasir, ETEC):
/// - Detects &amp; skips cover/copyright/blank answer-sheet pages (is_question_page)
/// - Ignores rotated numeric watermarks, copyright text, and publisher book-stack logos
/// - Places explanation BEFORE correct_label so unsolved banks are solved before selecting أ/ب/ج/د
/// - Supports strict JSON-schema structured outputs, LaTeX backslash repair, and 1-shot retry.
/// </summary>
public sealed class GemmaVlmClient
{
    private readonly HttpClient _httpClient;

    private const string SystemPromptNoThink =
        "You are a high-precision Arabic Saudi Qiyas (ETEC Qudurat/Tahsili) exam OCR and question extractor. " +
        "Return ONLY valid JSON matching the exact flat schema—no markdown fences, no commentary outside JSON.\n" +
        "CRITICAL RULES:\n" +
        "1) NON-QUESTION PAGES: If the image is a cover page, copyright warning, table of contents, or blank bubble answer sheet (نموذج الإجابات / checkboxes / QR code with no question text), set is_question_page=false and questions=[].\n" +
        "2) IGNORE WATERMARKS & CLUTTER: Completely ignore rotated/upside-down user ID numbers (e.g. 1145205542), repeated copyright notices (elmonsf.com, ALMONSEF, جميع المحتويات المنشورة محفوظة), badges like (صيغة مشابهة / أرقام مشابهة), and question-number pills (سؤال ١٥). NEVER copy watermarks or question numbers into stem or options.\n" +
        "3) ARABIC RTL OPTIONS: Choices are often arranged horizontally Right-to-Left: أ (rightmost), ب, ج, د (leftmost), OR in a 2x2 grid for قارن بين (Quantitative Comparison) where القيمة الأولى & القيمة الثانية belong in stem, and option_a..option_d are the four comparison choices.\n" +
        "4) MATH PRECISION: Preserve exact exponents, fractions, roots, decimals, negative signs, and Arabic variables (س، ص، ن، م، ع) inside $...$ LaTeX (e.g. $10^{20}$, $\\frac{1}{10}$, $\\sqrt{3}$). Double-escape backslashes in JSON.\n" +
        "5) DIAGRAM BBOX: Provide diagram_bbox as [ymin, xmin, ymax, xmax] (0 to 1000) ONLY if there is an actual math geometry figure, bar chart, line chart, pie chart, or data table needed to solve the question. NEVER box the publisher's stack-of-books logo on the left corner, decorative book background, or text. If no real figure/chart/table exists, set diagram_bbox to null.\n" +
        "6) SOLVE BEFORE KEY: Write a concise 1-2 line Arabic calculation/reasoning in explanation FIRST, then set correct_label to the matching choice letter (أ, ب, ج, د), or \"\" if truly unsolvable.";

    private const string UserPrompt =
        "اقرأ هذه الصورة المستخرجة من ملف أسئلة قياس وأعد JSON مطابقاً للمخطط فقط:\n" +
        "- إذا كانت صفحة غلاف أو تحذير حقوق أو نموذج إجابات فارغ (مربعات فارغة) بدون أسئلة، أعد is_question_page: false و questions: [].\n" +
        "- استخرج نص السؤال كاملاً في stem بدون رقم السؤال (مثل: سؤال ١٥) وبدون أي علامات مائية (أرقام مائلة أو نصوص حقوق نشر أو عبارة أرقام/صيغة مشابهة).\n" +
        "- في أسئلة «قارن بين» ضع «المقارنة الكمية» في instruction_header، واكتب القيمة الأولى والقيمة الثانية في stem بوضوح، ثم الاختيارات الأربعة في option_a..option_d.\n" +
        "- اقرأ الاختيارات من اليمين إلى اليسار بدقة: أ ثم ب ثم ج ثم د، وانتبه للأسس والكسور والفواصل العشرية واكتب المعادلات داخل $...$.\n" +
        "- اكتب خطوات الحل المختصرة في explanation أولاً ثم حدّد حرف الإجابة الصحيحة (أ أو ب أو ج أو د) في correct_label.\n" +
        "- ضع diagram_bbox بصيغة [ymin, xmin, ymax, xmax] من 0 إلى 1000 فقط للرسم الهندسي أو الرسم البياني أو الجدول المطلوب للحل، وتجاهل تماماً شعار الكتب الترويجي على اليسار (وإذا لم يوجد رسم حقيقي فاجعلها null).";

    public GemmaVlmClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<(bool Ok, string Message, List<string> AvailableModels)> TestConnectionAsync(
        VlmSettings settings,
        CancellationToken ct = default)
    {
        var models = new List<string>();
        try
        {
            string baseUrl = settings.BaseUrl.TrimEnd('/');
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(settings.ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await _httpClient.SendAsync(req, cts.Token);
            string body = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, $"فشل الاتصال بالخادم (HTTP {(int)resp.StatusCode}): {Truncate(body, 140)}", models);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in dataArr.EnumerateArray())
                    {
                        if (el.TryGetProperty("id", out var idEl) && idEl.GetString() is string id)
                            models.Add(id);
                    }
                }
            }
            catch
            {
                // Server responded 200 even if /models format differs
            }

            string modelNote = models.Count > 0
                ? $"النماذج المتاحة: {string.Join("، ", models.Take(5))}"
                : "الخادم متصل وجاهز لاستقبال الطلبات.";
            return (true, $"تم الاتصال بنجاح! {modelNote}", models);
        }
        catch (Exception ex)
        {
            return (false, $"تعذّر الاتصال بخادم النموذج المحلي ({settings.BaseUrl}): {ex.Message}", models);
        }
    }

    public async Task<TileExtractionOutcome> ExtractTileAsync(
        RasterizedTile tile,
        VlmSettings settings,
        CancellationToken ct = default)
    {
        byte[] imageBytes = await File.ReadAllBytesAsync(tile.InferenceImagePath, ct);
        string dataUri = "data:image/png;base64," + Convert.ToBase64String(imageBytes);

        // Attempt 1
        string? parseErr1 = null;
        var (ok1, raw1, err1) = await SendSingleRequestAsync(dataUri, settings, isRetry: false, previousError: null, ct);
        if (ok1 && JsonLatexSanitizer.TryDeserialize(raw1, out var parsed1, out parseErr1))
        {
            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = true,
                Retried = false,
                RawResponse = raw1,
                ParsedResult = parsed1
            };
        }

        string firstFailure = !ok1 ? (err1 ?? "فشل الاتصال") : (parseErr1 ?? "خطأ في صيغة JSON");

        // Automatic 1-shot retry for <= 2B VLM reliability
        string? parseErr2 = null;
        var (ok2, raw2, err2) = await SendSingleRequestAsync(dataUri, settings, isRetry: true, previousError: firstFailure, ct);
        if (ok2 && JsonLatexSanitizer.TryDeserialize(raw2, out var parsed2, out parseErr2))
        {
            return new TileExtractionOutcome
            {
                Tile = tile,
                Succeeded = true,
                Retried = true,
                RawResponse = raw2,
                ParsedResult = parsed2
            };
        }

        string finalError = !ok2 ? (err2 ?? firstFailure) : (parseErr2 ?? firstFailure);
        return new TileExtractionOutcome
        {
            Tile = tile,
            Succeeded = false,
            Retried = true,
            ErrorMessage = $"تعذّر الاستخراج الآلي بعد محاولتين (معلَّم للمراجعة اليدوية): {finalError}",
            RawResponse = string.IsNullOrEmpty(raw2) ? raw1 : raw2
        };
    }

    private async Task<(bool Ok, string Content, string? Error)> SendSingleRequestAsync(
        string imageDataUri,
        VlmSettings settings,
        bool isRetry,
        string? previousError,
        CancellationToken ct)
    {
        string endpoint = $"{settings.BaseUrl.TrimEnd('/')}/chat/completions";

        string promptText = isRetry
            ? $"{UserPrompt}\n\nتنبيه هام: المحاولة السابقة فشلت في تحليل JSON ({previousError}). أعد كائن JSON صالحاً فقط بدون أي نص إضافي أو علامات ```."
            : UserPrompt;

        var payload = BuildChatCompletionPayload(imageDataUri, promptText, settings, includeStrictSchema: settings.UseStrictJsonSchema, temperature: isRetry ? 0.0 : 0.05);

        var (statusCode, responseBody, errorMsg) = await PostJsonAsync(endpoint, payload, settings, ct);

        // Graceful fallback if local server rejects strict json_schema (e.g., older llama.cpp/LM Studio build)
        if (statusCode == 400 && settings.UseStrictJsonSchema)
        {
            var fallbackPayload = BuildChatCompletionPayload(imageDataUri, promptText, settings, includeStrictSchema: false, temperature: 0.0);
            (statusCode, responseBody, errorMsg) = await PostJsonAsync(endpoint, fallbackPayload, settings, ct);
        }

        if (statusCode < 200 || statusCode >= 300)
        {
            return (false, responseBody, errorMsg ?? $"HTTP {statusCode}: {Truncate(responseBody, 220)}");
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var choices = doc.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() == 0)
                return (false, responseBody, "لم يرجع النموذج أي مخرجات في choices.");

            var msg = choices[0].GetProperty("message");
            string content = msg.TryGetProperty("content", out var contentEl)
                ? contentEl.GetString() ?? string.Empty
                : string.Empty;

            return (true, content, null);
        }
        catch (Exception ex)
        {
            return (false, responseBody, $"استجابة خادم غير متوقعة: {ex.Message}");
        }
    }

    private async Task<(int StatusCode, string Body, string? Error)> PostJsonAsync(
        string endpoint,
        JsonObject payload,
        VlmSettings settings,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (!string.IsNullOrWhiteSpace(settings.ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

            req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 30, 600)));

            using var resp = await _httpClient.SendAsync(req, cts.Token);
            string body = await resp.Content.ReadAsStringAsync(cts.Token);
            return ((int)resp.StatusCode, body, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (0, string.Empty, ex.Message);
        }
    }

    private static JsonObject BuildChatCompletionPayload(
        string imageDataUri,
        string userPromptText,
        VlmSettings settings,
        bool includeStrictSchema,
        double temperature)
    {
        var root = new JsonObject
        {
            ["model"] = settings.Model,
            ["temperature"] = temperature,
            ["max_tokens"] = 2048,
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = SystemPromptNoThink
                },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = userPromptText
                        },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject
                            {
                                ["url"] = imageDataUri,
                                ["detail"] = string.IsNullOrWhiteSpace(settings.ImageDetail) ? "high" : settings.ImageDetail
                            }
                        }
                    }
                }
            }
        };

        // Explicitly disable reasoning/thinking tokens for fast deterministic OCR on Gemma 4 / Qwen3-VL
        if (settings.DisableThinking)
        {
            root["enable_thinking"] = false;
            root["chat_template_kwargs"] = new JsonObject
            {
                ["enable_thinking"] = false
            };
        }

        if (includeStrictSchema)
        {
            root["response_format"] = BuildStrictUltraFlatJsonSchema();
        }
        else
        {
            root["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        return root;
    }

    private static JsonObject BuildStrictUltraFlatJsonSchema()
    {
        // Note: "explanation" is deliberately ordered BEFORE "correct_label" so autoregressive 2B VLMs
        // work out the calculation on unsolved Qiyas banks before choosing أ / ب / ج / د!
        var questionProps = new JsonObject
        {
            ["domain"] = new JsonObject { ["type"] = "string" },
            ["sub_skill"] = new JsonObject { ["type"] = "string" },
            ["difficulty"] = new JsonObject { ["type"] = "integer" },
            ["instruction_header"] = new JsonObject { ["type"] = "string" },
            ["stem"] = new JsonObject { ["type"] = "string" },
            ["option_a"] = new JsonObject { ["type"] = "string" },
            ["option_b"] = new JsonObject { ["type"] = "string" },
            ["option_c"] = new JsonObject { ["type"] = "string" },
            ["option_d"] = new JsonObject { ["type"] = "string" },
            ["explanation"] = new JsonObject { ["type"] = "string" },
            ["correct_label"] = new JsonObject { ["type"] = "string" },
            ["diagram_bbox"] = new JsonObject
            {
                ["anyOf"] = new JsonArray
                {
                    new JsonObject { ["type"] = "null" },
                    new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "integer" },
                        ["minItems"] = 4,
                        ["maxItems"] = 4
                    }
                }
            }
        };

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray { "is_question_page", "stimulus_text", "questions" },
            ["properties"] = new JsonObject
            {
                ["is_question_page"] = new JsonObject { ["type"] = "boolean" },
                ["stimulus_text"] = new JsonObject { ["type"] = "string" },
                ["questions"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray
                        {
                            "domain", "sub_skill", "difficulty", "instruction_header",
                            "stem", "option_a", "option_b", "option_c", "option_d",
                            "explanation", "correct_label", "diagram_bbox"
                        },
                        ["properties"] = questionProps
                    }
                }
            }
        };

        return new JsonObject
        {
            ["type"] = "json_schema",
            ["json_schema"] = new JsonObject
            {
                ["name"] = "qiyas_page_extraction",
                ["strict"] = true,
                ["schema"] = schema
            }
        };
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";
}
