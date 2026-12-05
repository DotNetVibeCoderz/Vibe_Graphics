namespace Blitz.Net.AI.Content;

/// <summary>
/// Creates <see cref="IImageGenerator"/>s from configuration, mirroring the <c>BLITZ_LLM_*</c> variables:
/// <list type="bullet">
/// <item><c>BLITZ_IMAGE_PROVIDER</c>: <c>openai</c> | <c>azure</c> | <c>procedural</c> (offline) | <c>none</c></item>
/// <item><c>BLITZ_IMAGE_ENDPOINT</c>: base URL (required for azure; optional for openai)</item>
/// <item><c>BLITZ_IMAGE_API_KEY</c>: the key</item>
/// <item><c>BLITZ_IMAGE_MODEL</c>: model id or Azure deployment name (default <c>gpt-image-1</c>)</item>
/// <item><c>BLITZ_IMAGE_API_VERSION</c>: Azure api-version for deployment URLs (optional)</item>
/// </list>
/// <see cref="FromEnvironment"/> returns null when nothing usable is configured;
/// <see cref="FromEnvironmentOrOffline"/> falls back to the <see cref="ProceduralImageGenerator"/>, so callers always
/// get something that works.
/// </summary>
public static class ImageGeneratorFactory
{
    public const string ProviderVariable = "BLITZ_IMAGE_PROVIDER";
    public const string EndpointVariable = "BLITZ_IMAGE_ENDPOINT";
    public const string ApiKeyVariable = "BLITZ_IMAGE_API_KEY";
    public const string ModelVariable = "BLITZ_IMAGE_MODEL";
    public const string ApiVersionVariable = "BLITZ_IMAGE_API_VERSION";

    public static IImageGenerator? FromEnvironment(HttpClient? http = null) =>
        Create(Environment.GetEnvironmentVariable(ProviderVariable),
               Environment.GetEnvironmentVariable(EndpointVariable),
               Environment.GetEnvironmentVariable(ApiKeyVariable),
               Environment.GetEnvironmentVariable(ModelVariable),
               Environment.GetEnvironmentVariable(ApiVersionVariable), http);

    /// <summary><see cref="FromEnvironment"/>, or the offline procedural generator when nothing is configured.</summary>
    public static IImageGenerator FromEnvironmentOrOffline(HttpClient? http = null) => FromEnvironment(http) ?? new ProceduralImageGenerator();

    /// <summary>Creates a generator from explicit values (same rules as <see cref="FromEnvironment"/>).</summary>
    public static IImageGenerator? Create(string? provider, string? endpoint, string? apiKey, string? model, string? apiVersion = null, HttpClient? http = null)
    {
        provider = provider?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(provider) || provider is "none") return null;
        string? key = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        string? ep = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim();
        string mdl = string.IsNullOrWhiteSpace(model) ? "gpt-image-1" : model.Trim();
        string? ver = string.IsNullOrWhiteSpace(apiVersion) ? null : apiVersion.Trim();

        return provider switch
        {
            "procedural" or "offline" => new ProceduralImageGenerator(),
            "openai" => key == null ? null : OpenAIImageGenerator.ForOpenAI(key, mdl, ep, http),
            "azure" or "azure-openai" => key == null || ep == null ? null : OpenAIImageGenerator.ForAzure(ep, key, mdl, ver, http),
            _ => throw new ArgumentException($"Unknown image provider '{provider}'. Use openai, azure, procedural or none."),
        };
    }
}
