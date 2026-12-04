using System.Text.Json;

namespace Blitz.Net.AI.Llm;

/// <summary>Helpers for pulling structured data out of model output.</summary>
public static class LlmText
{
    /// <summary>
    /// Extracts the first JSON object from text that may contain prose or ```json fences. Returns null when
    /// no balanced object is found. String contents (including braces inside strings) are respected.
    /// </summary>
    public static string? ExtractJsonObject(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int start = text.IndexOf('{');
        while (start >= 0)
        {
            int depth = 0; bool inString = false, escape = false;
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0)
                {
                    string candidate = text[start..(i + 1)];
                    try { using var _ = JsonDocument.Parse(candidate); return candidate; }
                    catch (JsonException) { break; }
                }
            }
            start = text.IndexOf('{', start + 1);
        }
        return null;
    }

    /// <summary>Extracts the content of the first fenced code block (optionally of a given language), or null.</summary>
    public static string? ExtractCodeBlock(string text, string? language = null)
    {
        int i = 0;
        while ((i = text.IndexOf("```", i, StringComparison.Ordinal)) >= 0)
        {
            int lineEnd = text.IndexOf('\n', i);
            if (lineEnd < 0) return null;
            string lang = text[(i + 3)..lineEnd].Trim();
            int end = text.IndexOf("```", lineEnd + 1, StringComparison.Ordinal);
            if (end < 0) return text[(lineEnd + 1)..].TrimEnd();
            if (language == null || lang.Equals(language, StringComparison.OrdinalIgnoreCase) || (language == "csharp" && lang is "cs" or "c#" or "C#"))
                return text[(lineEnd + 1)..end].TrimEnd();
            i = end + 3;
        }
        return null;
    }

    /// <summary>Rough token estimate (~4 characters per token for English) used for budget trimming.</summary>
    public static int EstimateTokens(string text) => string.IsNullOrEmpty(text) ? 0 : text.Length / 4 + 1;
}
