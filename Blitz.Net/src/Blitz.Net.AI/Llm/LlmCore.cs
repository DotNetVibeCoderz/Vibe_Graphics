using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

namespace Blitz.Net.AI.Llm;

/// <summary>Who wrote a chat message.</summary>
public enum ChatRole : byte { System, User, Assistant }

/// <summary>One message of a chat conversation.</summary>
public readonly record struct ChatMessage(ChatRole Role, string Content)
{
    public static ChatMessage System(string content) => new(ChatRole.System, content);
    public static ChatMessage User(string content) => new(ChatRole.User, content);
    public static ChatMessage Assistant(string content) => new(ChatRole.Assistant, content);
}

/// <summary>A provider-neutral chat completion request.</summary>
public sealed class LlmRequest
{
    public LlmRequest() { }
    public LlmRequest(IEnumerable<ChatMessage> messages) => Messages.AddRange(messages);

    public List<ChatMessage> Messages { get; } = new();
    /// <summary>Sampling temperature. Providers/models that reject custom temperatures ignore it (see client docs).</summary>
    public float? Temperature { get; set; }
    /// <summary>Output token cap. Null uses the client's default.</summary>
    public int? MaxTokens { get; set; }
    /// <summary>Overrides the client's default model for this request.</summary>
    public string? Model { get; set; }
    /// <summary>Ask for a JSON object response (OpenAI <c>response_format: json_object</c>; prompt-enforced elsewhere).</summary>
    public bool JsonMode { get; set; }

    public static LlmRequest From(string system, string user) => new([ChatMessage.System(system), ChatMessage.User(user)]);
}

/// <summary>A completed chat response.</summary>
public sealed class LlmResponse
{
    public string Text { get; init; } = "";
    /// <summary>Provider stop reason, e.g. "stop", "length", "end_turn", "max_tokens", "refusal".</summary>
    public string? FinishReason { get; init; }
    public string? Model { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }

    /// <summary>True when the model declined (Anthropic <c>stop_reason: refusal</c> / OpenAI <c>content_filter</c>).</summary>
    public bool IsRefusal => FinishReason is "refusal" or "content_filter";
    /// <summary>True when the output was cut by the token cap.</summary>
    public bool IsTruncated => FinishReason is "length" or "max_tokens";
}

/// <summary>Error returned by an LLM provider.</summary>
public sealed class LlmException(string message, HttpStatusCode? status = null, string? body = null, Exception? inner = null) : Exception(message, inner)
{
    public HttpStatusCode? StatusCode { get; } = status;
    /// <summary>Raw response body (never contains the API key).</summary>
    public string? ResponseBody { get; } = body;
}

/// <summary>
/// A chat-completion client. Implementations: <see cref="OpenAICompatibleClient"/> (OpenAI, Azure OpenAI,
/// DeepSeek and other OpenAI-format servers) and <see cref="AnthropicClient"/> (Claude). All implementations
/// use HttpClient + source-generated System.Text.Json, so they work under Native AOT and WebAssembly.
/// </summary>
public interface ILlmClient
{
    /// <summary>Provider name, e.g. "openai", "azure", "deepseek", "anthropic".</summary>
    string Provider { get; }
    /// <summary>Default model id.</summary>
    string Model { get; }
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
    /// <summary>Streams text deltas as they arrive.</summary>
    IAsyncEnumerable<string> StreamAsync(LlmRequest request, CancellationToken cancellationToken = default);
}

public static class LlmClientExtensions
{
    /// <summary>One-shot helper: system + user prompt → text.</summary>
    public static async Task<string> AskAsync(this ILlmClient client, string system, string user, float? temperature = null, int? maxTokens = null, CancellationToken ct = default)
    {
        var req = LlmRequest.From(system, user);
        req.Temperature = temperature; req.MaxTokens = maxTokens;
        return (await client.CompleteAsync(req, ct).ConfigureAwait(false)).Text;
    }

    /// <summary>Collects a stream into one string (handy in tests).</summary>
    public static async Task<string> StreamToStringAsync(this ILlmClient client, LlmRequest request, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await foreach (var chunk in client.StreamAsync(request, ct).ConfigureAwait(false)) sb.Append(chunk);
        return sb.ToString();
    }
}

/// <summary>A minimal Server-Sent Events reader (the streaming wire format used by both OpenAI and Anthropic).</summary>
public static class SseReader
{
    /// <summary>Yields (event name or null, data) pairs. Multi-line data fields are joined with '\n'.</summary>
    public static async IAsyncEnumerable<(string? Event, string Data)> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? evt = null;
        var data = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line == null) break;
            if (line.Length == 0)
            {
                if (data.Length > 0) yield return (evt, data.ToString());
                evt = null; data.Clear();
                continue;
            }
            if (line[0] == ':') continue; // comment / keep-alive
            int colon = line.IndexOf(':');
            string field = colon < 0 ? line : line[..colon];
            string value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            if (field == "event") evt = value;
            else if (field == "data") { if (data.Length > 0) data.Append('\n'); data.Append(value); }
        }
        if (data.Length > 0) yield return (evt, data.ToString());
    }
}

internal static class LlmHttp
{
    private static HttpClient? _shared;

    /// <summary>One shared HttpClient for clients created without one (avoids socket exhaustion).</summary>
    public static HttpClient Shared => _shared ??= new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

    public static string TrimBody(string body) => body.Length > 2000 ? body[..2000] + "…" : body;
}
