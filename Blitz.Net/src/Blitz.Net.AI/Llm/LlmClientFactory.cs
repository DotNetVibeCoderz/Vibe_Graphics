namespace Blitz.Net.AI.Llm;

/// <summary>
/// Creates <see cref="ILlmClient"/>s from configuration. <see cref="FromEnvironment"/> reads:
/// <list type="bullet">
/// <item><c>BLITZ_LLM_PROVIDER</c>: <c>openai</c> | <c>azure</c> | <c>deepseek</c> | <c>anthropic</c> | <c>compatible</c> (any OpenAI-format server) | <c>none</c></item>
/// <item><c>BLITZ_LLM_ENDPOINT</c>: base URL (required for azure and compatible; optional otherwise)</item>
/// <item><c>BLITZ_LLM_API_KEY</c>: the key</item>
/// <item><c>BLITZ_LLM_MODEL</c>: model id / Azure deployment name (optional; provider default otherwise)</item>
/// <item><c>BLITZ_LLM_WORKSPACE_ID</c>: Anthropic workspace id, only for keys not scoped to a workspace (optional)</item>
/// </list>
/// Returns null when nothing is configured, so features fall back to their offline behaviour.
/// </summary>
public static class LlmClientFactory
{
    public const string ProviderVariable = "BLITZ_LLM_PROVIDER";
    public const string EndpointVariable = "BLITZ_LLM_ENDPOINT";
    public const string ApiKeyVariable = "BLITZ_LLM_API_KEY";
    public const string ModelVariable = "BLITZ_LLM_MODEL";
    public const string WorkspaceVariable = "BLITZ_LLM_WORKSPACE_ID";

    public static ILlmClient? FromEnvironment(HttpClient? http = null) =>
        Create(Environment.GetEnvironmentVariable(ProviderVariable),
               Environment.GetEnvironmentVariable(EndpointVariable),
               Environment.GetEnvironmentVariable(ApiKeyVariable),
               Environment.GetEnvironmentVariable(ModelVariable), http,
               Environment.GetEnvironmentVariable(WorkspaceVariable));

    /// <summary>Creates a client from explicit values (same rules as <see cref="FromEnvironment"/>).</summary>
    public static ILlmClient? Create(string? provider, string? endpoint, string? apiKey, string? model, HttpClient? http = null, string? workspaceId = null)
    {
        provider = provider?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(provider) || provider == "none" || provider == "offline") return null;
        bool hasKey = !string.IsNullOrWhiteSpace(apiKey);
        string? ep = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim();
        string? mdl = string.IsNullOrWhiteSpace(model) ? null : model.Trim();

        switch (provider)
        {
            case "anthropic" or "claude":
                if (!hasKey) return null;
                var a = new AnthropicClientOptions { ApiKey = apiKey!.Trim() };
                if (mdl != null) a.Model = mdl;
                if (ep != null) a.Endpoint = ep;
                if (!string.IsNullOrWhiteSpace(workspaceId)) a.WorkspaceId = workspaceId.Trim();
                return new AnthropicClient(a, http);

            case "azure" or "azure-openai":
                if (!hasKey || ep == null || mdl == null) return null;
                return OpenAICompatibleClient.ForAzure(ep, apiKey!.Trim(), mdl, http);

            case "deepseek":
                if (!hasKey) return null;
                return OpenAICompatibleClient.ForDeepSeek(apiKey!.Trim(), mdl ?? "deepseek-chat", ep ?? "https://api.deepseek.com", http);

            case "openai":
                if (!hasKey) return null;
                var o = new OpenAIClientOptions { ApiKey = apiKey!.Trim(), Provider = "openai" };
                if (mdl != null) o.Model = mdl;
                if (ep != null) o.Endpoint = ep;
                return new OpenAICompatibleClient(o, http);

            case "compatible" or "ollama" or "lmstudio" or "vllm":
                if (ep == null) return null;
                return new OpenAICompatibleClient(new OpenAIClientOptions
                {
                    Endpoint = ep, ApiKey = apiKey?.Trim() ?? "", Model = mdl ?? "default", Provider = provider, TokenParameter = TokenLimitParameter.MaxTokens,
                }, http);

            default:
                throw new ArgumentException($"Unknown LLM provider '{provider}'. Use openai, azure, deepseek, anthropic, compatible or none.");
        }
    }
}
