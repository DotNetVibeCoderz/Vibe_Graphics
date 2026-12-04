using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Blitz.Net.AI.Llm;

/// <summary>How the API key is sent.</summary>
public enum ApiKeyHeaderStyle : byte
{
    /// <summary><c>Authorization: Bearer &lt;key&gt;</c> (OpenAI, DeepSeek, most compatible servers).</summary>
    Bearer,
    /// <summary><c>api-key: &lt;key&gt;</c> (Azure OpenAI).</summary>
    ApiKeyHeader,
}

/// <summary>Which JSON field carries the output token cap.</summary>
public enum TokenLimitParameter : byte
{
    /// <summary><c>max_completion_tokens</c> for gpt-5 / o-series model names, <c>max_tokens</c> otherwise; switches automatically if the server rejects the choice.</summary>
    Auto,
    MaxTokens,
    MaxCompletionTokens,
}

/// <summary>Settings for <see cref="OpenAICompatibleClient"/>.</summary>
public sealed class OpenAIClientOptions
{
    /// <summary>Base URL including the version segment, e.g. <c>https://api.openai.com/v1</c>.</summary>
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    /// <summary>Appended to <see cref="Endpoint"/>.</summary>
    public string ChatCompletionsPath { get; set; } = "/chat/completions";
    public string ApiKey { get; set; } = "";
    /// <summary>Model id (for Azure: the deployment name).</summary>
    public string Model { get; set; } = "gpt-5-mini";
    /// <summary>Reported by <see cref="ILlmClient.Provider"/>.</summary>
    public string Provider { get; set; } = "openai";
    public ApiKeyHeaderStyle AuthStyle { get; set; } = ApiKeyHeaderStyle.Bearer;
    public TokenLimitParameter TokenParameter { get; set; } = TokenLimitParameter.Auto;
    /// <summary>Never send temperature (some reasoning models only accept the default).</summary>
    public bool OmitTemperature { get; set; }
    /// <summary>When the server rejects a parameter (temperature, max_tokens), retry once without it / with the alternative and remember.</summary>
    public bool AutoRetryOnUnsupportedParameter { get; set; } = true;
    /// <summary>Optional <c>reasoning_effort</c> for reasoning models ("minimal", "low", "medium", "high").</summary>
    public string? ReasoningEffort { get; set; }
    /// <summary>Used when a request has no MaxTokens. Reasoning models spend part of it on hidden reasoning, so keep it generous.</summary>
    public int DefaultMaxTokens { get; set; } = 4096;
    /// <summary>Extra headers added to every request.</summary>
    public Dictionary<string, string> ExtraHeaders { get; } = new();
}

/// <summary>
/// Client for the OpenAI Chat Completions format: OpenAI, Azure OpenAI (v1 endpoint), DeepSeek and any
/// compatible server (vLLM, Ollama, LM Studio...). Handles the gpt-5-class differences automatically:
/// <c>max_completion_tokens</c> instead of <c>max_tokens</c>, and dropping a custom temperature the model rejects.
/// <code>
/// var llm = OpenAICompatibleClient.ForAzure("https://my-res.openai.azure.com", key, "gpt-5-mini");
/// var text = await llm.AskAsync("You are a pirate.", "Greet the player.");
/// </code>
/// </summary>
public sealed class OpenAICompatibleClient : ILlmClient
{
    private readonly HttpClient _http;
    private bool _temperatureRejected;
    private bool? _useCompletionTokens;

    public OpenAICompatibleClient(OpenAIClientOptions options, HttpClient? httpClient = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _http = httpClient ?? LlmHttp.Shared;
    }

    public OpenAIClientOptions Options { get; }
    public string Provider => Options.Provider;
    public string Model => Options.Model;

    public static OpenAICompatibleClient ForOpenAI(string apiKey, string model = "gpt-5-mini", HttpClient? http = null) =>
        new(new OpenAIClientOptions { ApiKey = apiKey, Model = model, Provider = "openai" }, http);

    /// <summary>DeepSeek (<c>https://api.deepseek.com</c>), e.g. model <c>deepseek-chat</c>.</summary>
    public static OpenAICompatibleClient ForDeepSeek(string apiKey, string model = "deepseek-chat", string endpoint = "https://api.deepseek.com", HttpClient? http = null) =>
        new(new OpenAIClientOptions { ApiKey = apiKey, Model = model, Endpoint = endpoint, Provider = "deepseek", TokenParameter = TokenLimitParameter.MaxTokens }, http);

    /// <summary>
    /// Azure OpenAI v1 endpoint: <c>{endpoint}/openai/v1/chat/completions</c> with the <c>api-key</c> header.
    /// <paramref name="deployment"/> is sent as the model.
    /// </summary>
    public static OpenAICompatibleClient ForAzure(string endpoint, string apiKey, string deployment, HttpClient? http = null)
    {
        string baseUrl = endpoint.TrimEnd('/');
        if (!baseUrl.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase)) baseUrl += "/openai/v1";
        return new(new OpenAIClientOptions { ApiKey = apiKey, Model = deployment, Endpoint = baseUrl, Provider = "azure", AuthStyle = ApiKeyHeaderStyle.ApiKeyHeader }, http);
    }

    /// <summary>The URL requests are posted to.</summary>
    public string RequestUrl => Options.Endpoint.TrimEnd('/') + Options.ChatCompletionsPath;

    internal static bool IsReasoningModelName(string model)
    {
        var m = model.ToLowerInvariant();
        int slash = m.LastIndexOf('/');
        if (slash >= 0) m = m[(slash + 1)..];
        return m.StartsWith("gpt-5") || m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4");
    }

    internal OaiChatRequest BuildRequest(LlmRequest request, bool stream)
    {
        string model = request.Model ?? Options.Model;
        var body = new OaiChatRequest { Model = model };
        foreach (var m in request.Messages)
            body.Messages.Add(new OaiMessage { Role = m.Role switch { ChatRole.System => "system", ChatRole.Assistant => "assistant", _ => "user" }, Content = m.Content });

        if (request.Temperature is { } t && !Options.OmitTemperature && !_temperatureRejected) body.Temperature = t;

        int maxTokens = request.MaxTokens ?? Options.DefaultMaxTokens;
        bool completionTokens = _useCompletionTokens ?? Options.TokenParameter switch
        {
            TokenLimitParameter.MaxTokens => false,
            TokenLimitParameter.MaxCompletionTokens => true,
            _ => IsReasoningModelName(model),
        };
        if (completionTokens) body.MaxCompletionTokens = maxTokens; else body.MaxTokens = maxTokens;
        body.ReasoningEffort = Options.ReasoningEffort;
        if (request.JsonMode) body.ResponseFormat = new OaiResponseFormat();
        if (stream) { body.Stream = true; body.StreamOptions = new OaiStreamOptions(); }
        return body;
    }

    private HttpRequestMessage CreateHttpRequest(OaiChatRequest body)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, RequestUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, LlmJsonContext.Default.OaiChatRequest), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(Options.ApiKey))
        {
            if (Options.AuthStyle == ApiKeyHeaderStyle.Bearer) msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey);
            else msg.Headers.TryAddWithoutValidation("api-key", Options.ApiKey);
        }
        foreach (var (k, v) in Options.ExtraHeaders) msg.Headers.TryAddWithoutValidation(k, v);
        if (body.Stream == true) msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return msg;
    }

    /// <summary>Sends with one adaptive retry per rejected parameter; returns a successful response.</summary>
    private async Task<HttpResponseMessage> SendAsync(LlmRequest request, bool stream, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var body = BuildRequest(request, stream);
            using var msg = CreateHttpRequest(body);
            var resp = await _http.SendAsync(msg, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return resp;

            string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var status = resp.StatusCode;
            resp.Dispose();
            if (Options.AutoRetryOnUnsupportedParameter && attempt < 3 && status == HttpStatusCode.BadRequest)
            {
                string err = ErrorText(text).ToLowerInvariant();
                if (body.Temperature != null && err.Contains("temperature")) { _temperatureRejected = true; continue; }
                if (body.MaxTokens != null && err.Contains("max_tokens") && err.Contains("max_completion_tokens")) { _useCompletionTokens = true; continue; }
                if (body.MaxCompletionTokens != null && err.Contains("max_completion_tokens") && (err.Contains("unrecognized") || err.Contains("unsupported") || err.Contains("unknown"))) { _useCompletionTokens = false; continue; }
            }
            throw new LlmException($"{Provider} request failed ({(int)status} {status}): {ErrorText(text)}", status, LlmHttp.TrimBody(text));
        }
    }

    private static string ErrorText(string body)
    {
        try
        {
            var r = JsonSerializer.Deserialize(body, LlmJsonContext.Default.OaiChatResponse);
            if (r?.Error?.Message is { } m) return m;
        }
        catch (JsonException) { }
        return LlmHttp.TrimBody(body);
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        using var resp = await SendAsync(request, false, cancellationToken).ConfigureAwait(false);
        string text = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseResponse(text);
    }

    internal static LlmResponse ParseResponse(string json)
    {
        OaiChatResponse? r;
        try { r = JsonSerializer.Deserialize(json, LlmJsonContext.Default.OaiChatResponse); }
        catch (JsonException e) { throw new LlmException("Invalid JSON from chat completions endpoint.", body: LlmHttp.TrimBody(json), inner: e); }
        if (r?.Error != null) throw new LlmException(r.Error.Message ?? "Unknown error", body: LlmHttp.TrimBody(json));
        var choice = r?.Choices is { Count: > 0 } c ? c[0] : null;
        return new LlmResponse
        {
            Text = choice?.Message?.Content ?? "",
            FinishReason = choice?.FinishReason,
            Model = r?.Model,
            InputTokens = r?.Usage?.PromptTokens ?? 0,
            OutputTokens = r?.Usage?.CompletionTokens ?? 0,
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var resp = await SendAsync(request, true, cancellationToken).ConfigureAwait(false);
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var (_, data) in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            if (data == "[DONE]") yield break;
            OaiChatResponse? chunk;
            try { chunk = JsonSerializer.Deserialize(data, LlmJsonContext.Default.OaiChatResponse); }
            catch (JsonException) { continue; }
            if (chunk?.Error != null) throw new LlmException(chunk.Error.Message ?? "Stream error", body: LlmHttp.TrimBody(data));
            if (chunk?.Choices is not { Count: > 0 } choices) continue; // usage-only chunk
            var delta = choices[0].Delta?.Content;
            if (!string.IsNullOrEmpty(delta)) yield return delta;
        }
    }
}
