using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Blitz.Net.AI.Llm;

/// <summary>Settings for <see cref="AnthropicClient"/>.</summary>
public sealed class AnthropicClientOptions
{
    /// <summary>Base URL; requests go to <c>{Endpoint}/v1/messages</c>.</summary>
    public string Endpoint { get; set; } = "https://api.anthropic.com";
    public string ApiKey { get; set; } = "";
    /// <summary>Default model. Claude Opus 5.5 unless you choose otherwise (e.g. <c>claude-sonnet-5-5</c>, <c>claude-haiku-5-5</c>).</summary>
    public string Model { get; set; } = "claude-opus-5-5";
    /// <summary>
    /// Value of the <c>anthropic-version</c> header. On <c>2026-10-21</c> and later the Messages API rejects
    /// <c>temperature</c>/<c>top_p</c>/<c>top_k</c>, so the client only sends temperature for older versions.
    /// </summary>
    public string ApiVersion { get; set; } = "2026-10-21";
    /// <summary>
    /// Optional <c>output_config.effort</c> ("low", "medium", "high", "xhigh", "max"). Current models think
    /// adaptively; effort is the knob for depth vs latency/cost. "low" suits snappy NPC chatter.
    /// </summary>
    public string? Effort { get; set; }
    /// <summary>
    /// Enables server-side refusal fallbacks (<c>fallbacks: "default"</c> with the
    /// <c>server-side-fallback-2026-07-01</c> beta) on models that support it (Opus 5.5 / 5, Sonnet 5.5, Fable 5.1 / 5.2).
    /// If a safety classifier declines, the API reruns the request on a fallback model inside the same call.
    /// </summary>
    public bool ServerSideFallback { get; set; } = true;
    /// <summary>Used when a request has no MaxTokens. Generous because adaptive thinking also consumes output tokens.</summary>
    public int DefaultMaxTokens { get; set; } = 16000;
    /// <summary>
    /// Workspace id sent as <c>anthropic-workspace-id</c>. Only needed for API keys that are not scoped to a
    /// workspace (the API answers 400 asking for it).
    /// </summary>
    public string? WorkspaceId { get; set; }
    /// <summary>Extra headers (e.g. additional <c>anthropic-beta</c> values).</summary>
    public Dictionary<string, string> ExtraHeaders { get; } = new();
}

/// <summary>
/// Client for the Anthropic Messages API (Claude), written against raw HTTP + source-generated JSON so it
/// needs no SDK and runs under Native AOT and in the browser. Supports non-streaming and SSE streaming.
/// <code>
/// var claude = new AnthropicClient(new AnthropicClientOptions { ApiKey = key, Model = "claude-opus-5-5", Effort = "low" });
/// var reply = await claude.CompleteAsync(LlmRequest.From("You are a shopkeeper.", "What do you sell?"));
/// </code>
/// System messages are sent as the top-level <c>system</c> field; consecutive messages with the same role
/// are merged; a trailing assistant message (prefill) is not supported by current models and is turned into
/// context instead.
/// </summary>
public sealed class AnthropicClient : ILlmClient
{
    public const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly HttpClient _http;

    public AnthropicClient(AnthropicClientOptions options, HttpClient? httpClient = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _http = httpClient ?? LlmHttp.Shared;
    }

    public AnthropicClient(string apiKey, string model = "claude-opus-5-5", HttpClient? http = null)
        : this(new AnthropicClientOptions { ApiKey = apiKey, Model = model }, http) { }

    public AnthropicClientOptions Options { get; }
    public string Provider => "anthropic";
    public string Model => Options.Model;
    public string RequestUrl => Options.Endpoint.TrimEnd('/') + "/v1/messages";

    /// <summary>Models that accept the server-side <c>fallbacks</c> parameter.</summary>
    internal static bool SupportsFallbacks(string model) =>
        model is "claude-opus-5-5" or "claude-opus-5" or "claude-sonnet-5-5" or "claude-fable-5-1" or "claude-fable-5-2";

    private bool SendsTemperature => string.CompareOrdinal(Options.ApiVersion, "2026-10-21") < 0;

    internal AntRequest BuildRequest(LlmRequest request, bool stream)
    {
        string model = request.Model ?? Options.Model;
        var body = new AntRequest { Model = model, MaxTokens = request.MaxTokens ?? Options.DefaultMaxTokens };
        var system = new StringBuilder();
        foreach (var m in request.Messages)
        {
            if (m.Role == ChatRole.System)
            {
                if (system.Length > 0) system.Append("\n\n");
                system.Append(m.Content);
                continue;
            }
            string role = m.Role == ChatRole.Assistant ? "assistant" : "user";
            if (body.Messages.Count > 0 && body.Messages[^1].Role == role) body.Messages[^1].Content += "\n\n" + m.Content;
            else body.Messages.Add(new AntMessage { Role = role, Content = m.Content });
        }
        if (body.Messages.Count == 0 || body.Messages[0].Role != "user") body.Messages.Insert(0, new AntMessage { Role = "user", Content = "(start)" });
        if (body.Messages[^1].Role == "assistant")
        {
            // Current models reject assistant prefill: keep the partial answer as context and ask to continue.
            body.Messages.Add(new AntMessage { Role = "user", Content = "Continue from your previous message." });
        }
        if (request.JsonMode) system.Append(system.Length > 0 ? "\n\n" : "").Append("Respond with a single valid JSON object only, no prose and no code fences.");
        if (system.Length > 0) body.System = system.ToString();
        if (request.Temperature is { } t && SendsTemperature) body.Temperature = t;
        if (!string.IsNullOrEmpty(Options.Effort)) body.OutputConfig = new AntOutputConfig { Effort = Options.Effort };
        if (Options.ServerSideFallback && SupportsFallbacks(model)) body.Fallbacks = "default";
        if (stream) body.Stream = true;
        return body;
    }

    private HttpRequestMessage CreateHttpRequest(AntRequest body)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, RequestUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, LlmJsonContext.Default.AntRequest), Encoding.UTF8, "application/json"),
        };
        msg.Headers.TryAddWithoutValidation("x-api-key", Options.ApiKey);
        msg.Headers.TryAddWithoutValidation("anthropic-version", Options.ApiVersion);
        if (!string.IsNullOrWhiteSpace(Options.WorkspaceId)) msg.Headers.TryAddWithoutValidation("anthropic-workspace-id", Options.WorkspaceId);
        var betas = new List<string>();
        if (body.Fallbacks != null) betas.Add(FallbackBeta);
        foreach (var (k, v) in Options.ExtraHeaders)
        {
            if (string.Equals(k, "anthropic-beta", StringComparison.OrdinalIgnoreCase)) betas.Add(v);
            else msg.Headers.TryAddWithoutValidation(k, v);
        }
        if (betas.Count > 0) msg.Headers.TryAddWithoutValidation("anthropic-beta", string.Join(',', betas));
        if (body.Stream == true) msg.Headers.Accept.ParseAdd("text/event-stream");
        return msg;
    }

    private async Task<HttpResponseMessage> SendAsync(AntRequest body, bool stream, CancellationToken ct)
    {
        using var msg = CreateHttpRequest(body);
        var resp = await _http.SendAsync(msg, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode) return resp;
        string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = resp.StatusCode;
        resp.Dispose();
        string message = LlmHttp.TrimBody(text);
        try
        {
            var err = JsonSerializer.Deserialize(text, LlmJsonContext.Default.AntResponse);
            if (err?.Error?.Message is { } m) message = $"{err.Error.Type}: {m}";
        }
        catch (JsonException) { }
        throw new LlmException($"anthropic request failed ({(int)status} {status}): {message}", status, LlmHttp.TrimBody(text));
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        using var resp = await SendAsync(BuildRequest(request, false), false, cancellationToken).ConfigureAwait(false);
        return ParseResponse(await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    internal static LlmResponse ParseResponse(string json)
    {
        AntResponse? r;
        try { r = JsonSerializer.Deserialize(json, LlmJsonContext.Default.AntResponse); }
        catch (JsonException e) { throw new LlmException("Invalid JSON from Messages API.", body: LlmHttp.TrimBody(json), inner: e); }
        if (r?.Error != null) throw new LlmException($"{r.Error.Type}: {r.Error.Message}", body: LlmHttp.TrimBody(json));
        var sb = new StringBuilder();
        // Only "text" blocks are the answer; thinking / fallback blocks are skipped.
        if (r?.Content != null) foreach (var b in r.Content) if (b.Type == "text" && b.Text != null) sb.Append(b.Text);
        return new LlmResponse
        {
            Text = sb.ToString(),
            FinishReason = r?.StopReason,
            Model = r?.Model,
            InputTokens = r?.Usage?.InputTokens ?? 0,
            OutputTokens = r?.Usage?.OutputTokens ?? 0,
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var resp = await SendAsync(BuildRequest(request, true), true, cancellationToken).ConfigureAwait(false);
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var (_, data) in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            AntStreamEvent? e;
            try { e = JsonSerializer.Deserialize(data, LlmJsonContext.Default.AntStreamEvent); }
            catch (JsonException) { continue; }
            switch (e?.Type)
            {
                case "content_block_delta" when e.Delta?.Type == "text_delta" && !string.IsNullOrEmpty(e.Delta.Text):
                    yield return e.Delta.Text!;
                    break;
                case "error":
                    throw new LlmException($"anthropic stream error: {e.Error?.Type}: {e.Error?.Message}", body: LlmHttp.TrimBody(data));
                case "message_stop":
                    yield break;
            }
        }
    }
}
