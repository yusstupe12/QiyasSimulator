using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QiyasSimulator.Ingestion.Models;

namespace QiyasSimulator.Ingestion.Services;

/// <summary>
/// Resilient JSON and LaTeX sanitizer tailored for ultra-small (&lt;= 2B) Vision-Language Models.
/// Strips markdown code fences and repairs unescaped LaTeX backslashes (\frac, \sqrt, \pi, \theta, etc.)
/// inside JSON string literals before deserialization.
/// </summary>
public static class JsonLatexSanitizer
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly string[] LatexCommandsStartingWithJsonEscapes =
    [
        "frac", "forall", // \f
        "times", "text", "theta", "triangle", "tan", "to", "top", // \t
        "right", "rho", "rangle", "Rightarrow", // \r
        "beta", "binom", "bar", "bmod", "bigcirc", "bullet", // \b
        "neq", "nu", "nabla", "notin", "nless", "ngtr" // \n
    ];

    public static string ExtractAndSanitizeJson(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return "{}";

        string trimmed = rawOutput.Trim();

        // Strip <think>...</think> if a model ignored disable-thinking
        int thinkEnd = trimmed.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (thinkEnd >= 0)
        {
            trimmed = trimmed[(thinkEnd + "</think>".Length)..].Trim();
        }

        // Strip markdown fences ```json ... ```
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0)
                trimmed = trimmed[(firstNewline + 1)..];
            int lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
                trimmed = trimmed[..lastFence];
            trimmed = trimmed.Trim();
        }

        // Slice to outermost JSON object
        int firstBrace = trimmed.IndexOf('{');
        int lastBrace = trimmed.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            trimmed = trimmed[firstBrace..(lastBrace + 1)];
        }

        return EscapeUnescapedLatexBackslashes(trimmed);
    }

    public static bool TryDeserialize(string rawOutput, out VlmPageExtractionResult? result, out string? error)
    {
        string cleaned = ExtractAndSanitizeJson(rawOutput);
        try
        {
            result = JsonSerializer.Deserialize<VlmPageExtractionResult>(cleaned, SerializerOptions);
            if (result is null)
            {
                error = "تعذّر تحليل استجابة النموذج إلى كائن JSON صالح.";
                return false;
            }

            result.Questions ??= new List<VlmExtractedQuestionDto>();

            if (!result.IsQuestionPage)
            {
                result.Questions.Clear();
                error = null;
                return true;
            }

            foreach (var q in result.Questions)
            {
                q.Stem = CleanExtractedText(q.Stem, stripLeadingQuestionBadge: true);
                q.OptionA = CleanExtractedText(q.OptionA, stripLeadingQuestionBadge: false);
                q.OptionB = CleanExtractedText(q.OptionB, stripLeadingQuestionBadge: false);
                q.OptionC = CleanExtractedText(q.OptionC, stripLeadingQuestionBadge: false);
                q.OptionD = CleanExtractedText(q.OptionD, stripLeadingQuestionBadge: false);
                q.Explanation = CleanExtractedText(q.Explanation, stripLeadingQuestionBadge: false);

                q.CorrectLabel = NormalizeArabicLabelOrEmpty(q.CorrectLabel);
                q.Difficulty = Math.Clamp(q.Difficulty == 0 ? 3 : q.Difficulty, 1, 5);
                if (string.IsNullOrWhiteSpace(q.Domain)) q.Domain = "كمي";
                if (string.IsNullOrWhiteSpace(q.SubSkill)) q.SubSkill = "عام";
                if (string.IsNullOrWhiteSpace(q.InstructionHeader)) q.InstructionHeader = "أسئلة الاختيار من متعدد";
            }

            result.Questions.RemoveAll(q => string.IsNullOrWhiteSpace(q.Stem));
            result.StimulusText = CleanExtractedText(result.StimulusText, stripLeadingQuestionBadge: false);

            error = null;
            return true;
        }
        catch (Exception ex)
        {
            result = null;
            error = ex.Message;
            return false;
        }
    }

    public static string NormalizeArabicLabel(string? label)
    {
        string normalized = NormalizeArabicLabelOrEmpty(label);
        return string.IsNullOrEmpty(normalized) ? "أ" : normalized;
    }

    public static string NormalizeArabicLabelOrEmpty(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return string.Empty;
        string t = label.Trim().Trim('(', ')', '.', '-', ':', ' ');
        return t.ToUpperInvariant() switch
        {
            "أ" or "ا" or "إ" or "آ" or "A" or "1" or "١" => "أ",
            "ب" or "B" or "2" or "٢" => "ب",
            "ج" or "C" or "3" or "٣" => "ج",
            "د" or "D" or "4" or "٤" => "د",
            _ => string.Empty
        };
    }

    private static readonly Regex WatermarkNoiseRegex = new(
        @"(©\s*20\d{2}\s*elmonsf\.com|ALMONSEF\s+EDUCATIONAL\s+TECHNOLOGIES(?:\s+RESEARCH\s*&\s*DEVELOPMENT(?:\s+L\.?L\.?C\.?)?)?|جميع\s+المحتويات\s+المنشورة\s+محفوظة(?:\s+لموقع)?(?:\s+للمنصف)?\.?|\b\d{8,12}\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LeadingQuestionPillRegex = new(
        @"^\s*(?:ال)?سؤال\s*[\d٠-٩]+\s*[:\-–—]?\s*",
        RegexOptions.Compiled);

    public static string CleanExtractedText(string? text, bool stripLeadingQuestionBadge)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string cleaned = WatermarkNoiseRegex.Replace(text, " ");
        if (stripLeadingQuestionBadge)
        {
            cleaned = LeadingQuestionPillRegex.Replace(cleaned, string.Empty);
        }
        cleaned = Regex.Replace(cleaned, @"[ \t]{2,}", " ");
        cleaned = Regex.Replace(cleaned, @"\n{3,}", "\n\n");
        return cleaned.Trim();
    }

    private static string EscapeUnescapedLatexBackslashes(string json)
    {
        var sb = new StringBuilder(json.Length + 64);
        bool inString = false;

        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];

            if (c == '"' && !IsPrecededByOddBackslashes(json, i))
            {
                inString = !inString;
                sb.Append(c);
                continue;
            }

            if (inString && c == '\\' && i + 1 < json.Length)
            {
                char next = json[i + 1];

                // Already escaped backslash: preserve both
                if (next == '\\')
                {
                    sb.Append("\\\\");
                    i++;
                    continue;
                }

                // Valid JSON quote or slash escape
                if (next is '"' or '/')
                {
                    sb.Append('\\');
                    sb.Append(next);
                    i++;
                    continue;
                }

                // Unicode escape \uXXXX
                if (next == 'u' && i + 5 < json.Length && IsHexQuad(json, i + 2))
                {
                    sb.Append(json, i, 6);
                    i += 5;
                    continue;
                }

                // Ambiguous escapes (\f, \t, \r, \b, \n): check if they actually start a LaTeX command
                if (next is 'f' or 't' or 'r' or 'b' or 'n')
                {
                    if (StartsLatexCommand(json, i + 1))
                    {
                        sb.Append("\\\\");
                        continue;
                    }

                    // Otherwise keep as valid JSON control escape
                    sb.Append('\\');
                    sb.Append(next);
                    i++;
                    continue;
                }

                // Any other backslash inside a JSON string (e.g. \sqrt, \pi, \circ, \angle, \left, \cdot, \%)
                // is illegal in JSON and MUST be double-escaped!
                sb.Append("\\\\");
                continue;
            }

            // Escape raw unescaped control newlines inside strings
            if (inString && c == '\n')
            {
                sb.Append("\\n");
                continue;
            }
            if (inString && c == '\r')
            {
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool StartsLatexCommand(string text, int indexAfterBackslash)
    {
        foreach (string cmd in LatexCommandsStartingWithJsonEscapes)
        {
            if (indexAfterBackslash + cmd.Length <= text.Length &&
                string.Compare(text, indexAfterBackslash, cmd, 0, cmd.Length, StringComparison.Ordinal) == 0)
            {
                // Make sure next char isn't just part of a random English word unless it matches exact command boundary
                int afterIdx = indexAfterBackslash + cmd.Length;
                if (afterIdx >= text.Length || !char.IsAsciiLetter(text[afterIdx]))
                    return true;
            }
        }
        return false;
    }

    private static bool IsHexQuad(string s, int start)
    {
        for (int k = 0; k < 4; k++)
        {
            char ch = s[start + k];
            bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    private static bool IsPrecededByOddBackslashes(string s, int index)
    {
        int count = 0;
        for (int k = index - 1; k >= 0 && s[k] == '\\'; k--)
            count++;
        return (count & 1) == 1;
    }
}
