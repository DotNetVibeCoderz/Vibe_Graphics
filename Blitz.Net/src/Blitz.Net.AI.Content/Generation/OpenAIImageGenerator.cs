using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Blitz.Net.Graphics;

namespace Blitz.Net.AI.Content;

/// <summary>Settings for <see cref="OpenAIImageGenerator"/>.</summary>
public sealed class OpenAIImageOptions
{
    /// <summary>
    /// Full URL requests are posted to. OpenAI: <c>https://api.openai.com/v1/images/generations</c>. Azure (deployment
    /// form): <c>https://RES.openai.azure.com/openai/deployments/DEPLOYMENT/images/generations?api-version=...</c>;
    /// Azure (v1 form): <c>https://RES.openai.azure.com/openai/v1/images/generations</c>.
    /// </summary>
    public string RequestUrl { get; set; } = "https://api.openai.com/v1/images/generations";
    public string ApiKey { get; set; } = "";
    /// <summary>Model id (for Azure: the deployment name).</summary>
    public string Model { get; set; } = "gpt-image-1";
    /// <summary>Reported by <see cref="IImageGenerator.Provider"/>.</summary>
    public string Provider { get; set; } = "openai";
    /// <summary>Send the key as <c>api-key</c> (Azure) instead of <c>Authorization: Bearer</c>.</summary>
    public bool UseApiKeyHeader { get; set; }
    /// <summary>Include <c>model</c> in the body. Azure's deployment URLs already name the model, so it is left out there.</summary>
    public bool SendModel { get; set; } = true;
    /// <summary>
    /// Ask for <c>response_format: b64_json</c>. Needed by DALL-E models (which default to URLs); gpt-image models
    /// always return base64 and reject the field, so it is only sent for model names starting with "dall-e".
    /// </summary>
    public bool? RequestBase64 { get; set; }
    /// <summary>
    /// Sizes the service accepts. The request size is mapped to the closest one by aspect ratio. Defaults to the
    /// gpt-image-1 set; use 256x256 / 512x512 / 1024x1024 for dall-e-2.
    /// </summary>
    public IReadOnlyList<(int Width, int Height)> SupportedSizes { get; set; } = [(1024, 1024), (1536, 1024), (1024, 1536)];
    /// <summary>Send <c>background: "transparent"</c> for transparent requests (gpt-image models only).</summary>
    public bool? SupportsTransparentBackground { get; set; }
    /// <summary>Extra headers added to every request.</summary>
    public Dictionary<string, string> ExtraHeaders { get; } = new();
}

/// <summary>
/// Client for the OpenAI Images API (<c>POST /images/generations</c>, base64 PNG response), which Azure OpenAI image
/// deployments also speak. JSON is written with <see cref="Utf8JsonWriter"/> and read with <see cref="JsonDocument"/>,
/// so it is trimming and Native AOT safe.
/// <code>
/// var gen = OpenAIImageGenerator.ForOpenAI(key);                                   // gpt-image-1
/// var gen = OpenAIImageGenerator.ForAzure("https://my-res.openai.azure.com", key, "gpt-image-1");
/// var images = await gen.GenerateAsync(new ImageRequest("a red slime, pixel art", 64, 64));
/// </code>
/// </summary>
public sealed class OpenAIImageGenerator : IImageGenerator
{
    /// <summary>Azure API version used by <see cref="ForAzure"/> for deployment URLs.</summary>
    public const string DefaultAzureApiVersion = "2025-04-01-preview";

    private static readonly Lazy<HttpClient> SharedHttp = new(() => new HttpClient { Timeout = TimeSpan.FromMinutes(5) });
    private readonly HttpClient _http;

    public OpenAIImageGenerator(OpenAIImageOptions options, HttpClient? httpClient = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _http = httpClient ?? SharedHttp.Value;
    }

    public OpenAIImageOptions Options { get; }
    public string Provider => Options.Provider;
    public string Model => Options.Model;
    public bool IsOffline => false;

    /// <summary>OpenAI (<c>https://api.openai.com/v1</c> unless <paramref name="endpoint"/> overrides the base URL).</summary>
    public static OpenAIImageGenerator ForOpenAI(string apiKey, string model = "gpt-image-1", string? endpoint = null, HttpClient? http = null)
    {
        string baseUrl = (endpoint ?? "https://api.openai.com/v1").TrimEnd('/');
        string url = baseUrl.EndsWith("/images/generations", StringComparison.OrdinalIgnoreCase) ? baseUrl : baseUrl + "/images/generations";
        return new(new OpenAIImageOptions { RequestUrl = url, ApiKey = apiKey, Model = model, Provider = "openai" }, http);
    }

    /// <summary>
    /// Azure OpenAI image deployment. <paramref name="endpoint"/> is the resource URL
    /// (<c>https://RES.openai.azure.com</c>, also accepted with <c>/openai/v1</c> to use the v1 API). The
    /// deployment form posts to <c>/openai/deployments/{deployment}/images/generations?api-version=…</c> with the
    /// <c>api-key</c> header.
    /// </summary>
    public static OpenAIImageGenerator ForAzure(string endpoint, string apiKey, string deployment, string? apiVersion = null, HttpClient? http = null)
    {
        string baseUrl = endpoint.Trim().TrimEnd('/');
        var o = new OpenAIImageOptions { ApiKey = apiKey, Model = deployment, Provider = "azure", UseApiKeyHeader = true };
        if (baseUrl.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase))
        {
            o.RequestUrl = baseUrl + "/images/generations";
        }
        else
        {
            // A full deployment URL is taken as is; otherwise build it from the resource root.
            int cut = baseUrl.IndexOf("/openai", StringComparison.OrdinalIgnoreCase);
            string root = cut >= 0 ? baseUrl[..cut] : baseUrl;
            o.RequestUrl = $"{root}/openai/deployments/{Uri.EscapeDataString(deployment)}/images/generations?api-version={apiVersion ?? DefaultAzureApiVersion}";
            o.SendModel = false;
        }
        return new(o, http);
    }

    private bool IsDallE => Model.StartsWith("dall-e", StringComparison.OrdinalIgnoreCase);
    private bool IsGptImage => !IsDallE;

    /// <summary>The size sent for a request: the supported size closest in aspect ratio, then the smallest.</summary>
    public (int Width, int Height) ChooseSize(int width, int height)
    {
        double aspect = (double)width / height;
        var best = Options.SupportedSizes[0];
        double bestScore = double.MaxValue;
        foreach (var s in Options.SupportedSizes)
        {
            double score = Math.Abs(Math.Log((double)s.Width / s.Height / aspect)) * 1000 + s.Width * s.Height / 1e6;
            if (score < bestScore) { bestScore = score; best = s; }
        }
        return best;
    }

    /// <summary>Builds the JSON body (public for tests and logging; contains no key).</summary>
    public string BuildRequestJson(ImageRequest request)
    {
        var (w, h) = ChooseSize(request.Width, request.Height);
        using var ms = new MemoryStream();
        using (var j = new Utf8JsonWriter(ms))
        {
            j.WriteStartObject();
            if (Options.SendModel) j.WriteString("model", Model);
            j.WriteString("prompt", request.FullPrompt);
            j.WriteNumber("n", Math.Clamp(request.Count, 1, 10));
            j.WriteString("size", $"{w}x{h}");
            if (!string.IsNullOrEmpty(request.Quality)) j.WriteString("quality", request.Quality);
            if (request.TransparentBackground && (Options.SupportsTransparentBackground ?? IsGptImage)) j.WriteString("background", "transparent");
            if (Options.RequestBase64 ?? IsDallE) j.WriteString("response_format", "b64_json");
            if (IsGptImage) j.WriteString("output_format", "png");
            j.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async Task<IReadOnlyList<GeneratedImage>> GenerateAsync(ImageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var msg = new HttpRequestMessage(HttpMethod.Post, Options.RequestUrl)
        {
            Content = new StringContent(BuildRequestJson(request), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(Options.ApiKey))
        {
            if (Options.UseApiKeyHeader) msg.Headers.TryAddWithoutValidation("api-key", Options.ApiKey);
            else msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey);
        }
        foreach (var (k, v) in Options.ExtraHeaders) msg.Headers.TryAddWithoutValidation(k, v);

        using var response = await _http.SendAsync(msg, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ImageGenerationException($"{Provider} image request failed ({(int)response.StatusCode} {response.StatusCode}): {ErrorMessage(body)}", (int)response.StatusCode);

        return await ParseResponseAsync(body, request.Prompt, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Decodes a response body: <c>data[].b64_json</c> (or <c>data[].url</c>, which is downloaded).</summary>
    internal async Task<IReadOnlyList<GeneratedImage>> ParseResponseAsync(string body, string prompt, CancellationToken ct)
    {
        var list = new List<GeneratedImage>();
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new ImageGenerationException($"{Provider} returned no image data: {Trim(body)}");
        foreach (var item in data.EnumerateArray())
        {
            string? revised = item.TryGetProperty("revised_prompt", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
            byte[] bytes;
            if (item.TryGetProperty("b64_json", out var b64) && b64.ValueKind == JsonValueKind.String)
                bytes = Convert.FromBase64String(b64.GetString()!);
            else if (item.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                bytes = await _http.GetByteArrayAsync(url.GetString(), ct).ConfigureAwait(false);
            else continue;
            list.Add(new GeneratedImage(DecodeImage(bytes), Provider, prompt, revised));
        }
        if (list.Count == 0) throw new ImageGenerationException($"{Provider} returned an empty image list.");
        return list;
    }

    private static Texture2D DecodeImage(byte[] bytes)
    {
        if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != (byte)'P')
            throw new ImageGenerationException("The image service returned a non-PNG image; request output_format \"png\".");
        using var ms = new MemoryStream(bytes);
        return PngCodec.Decode(ms);
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
                return e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) ? m.GetString() ?? Trim(body) : e.ToString();
        }
        catch (JsonException) { }
        return Trim(body);
    }

    private static string Trim(string s) => s.Length > 400 ? s[..400] + "…" : s;
}
