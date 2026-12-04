using Blitz.Net.AI.Llm;

namespace Blitz.Net.AI.Tests;

/// <summary>
/// A fact that only runs when all the named environment variables are set (live provider tests).
/// Keys are read from the environment at run time and never written anywhere.
/// </summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute(params string[] variables)
    {
        var missing = variables.Where(v => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v))).ToArray();
        if (missing.Length > 0) Skip = "Live LLM test: set " + string.Join(", ", missing);
    }
}

/// <summary>
/// Live tests against real providers. Configure with:
/// BLITZ_TEST_AZURE_ENDPOINT / BLITZ_TEST_AZURE_KEY / BLITZ_TEST_AZURE_MODEL (e.g. gpt-5-mini),
/// BLITZ_TEST_ANTHROPIC_KEY / BLITZ_TEST_ANTHROPIC_MODEL (e.g. claude-sonnet-5-5) / BLITZ_TEST_ANTHROPIC_WORKSPACE_ID (only for unscoped keys),
/// BLITZ_TEST_DEEPSEEK_KEY / BLITZ_TEST_DEEPSEEK_MODEL.
/// </summary>
public class LiveLlmTests
{
    private static string Env(string name, string fallback = "") => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static ILlmClient Azure() =>
        OpenAICompatibleClient.ForAzure(Env("BLITZ_TEST_AZURE_ENDPOINT"), Env("BLITZ_TEST_AZURE_KEY"), Env("BLITZ_TEST_AZURE_MODEL", "gpt-5-mini"));

    private static ILlmClient Anthropic() =>
        new AnthropicClient(new AnthropicClientOptions { ApiKey = Env("BLITZ_TEST_ANTHROPIC_KEY"), Model = Env("BLITZ_TEST_ANTHROPIC_MODEL", "claude-opus-5-5"), Effort = "low", WorkspaceId = Env("BLITZ_TEST_ANTHROPIC_WORKSPACE_ID") });

    private static ILlmClient DeepSeek() =>
        OpenAICompatibleClient.ForDeepSeek(Env("BLITZ_TEST_DEEPSEEK_KEY"), Env("BLITZ_TEST_DEEPSEEK_MODEL", "deepseek-chat"));

    private static async Task CheckClient(ILlmClient client)
    {
        // temperature is set on purpose: clients must cope with models that reject it
        var req = LlmRequest.From("You are a terse assistant.", "Reply with exactly the word: pong");
        req.Temperature = 0.3f; req.MaxTokens = 2000;
        var resp = await client.CompleteAsync(req);
        Assert.Contains("pong", resp.Text, StringComparison.OrdinalIgnoreCase);

        var streamed = await client.StreamToStringAsync(LlmRequest.From("You are a terse assistant.", "Count from 1 to 5 separated by spaces. Nothing else."));
        Assert.Contains("3", streamed);
    }

    private static async Task CheckNpcAndLevel(ILlmClient client)
    {
        var npc = new NpcAgent(new NpcPersona
        {
            Name = "Bram", Role = "blacksmith of Oakvale", Personality = "gruff but kind",
            Facts = ["Iron swords cost 30 gold.", "The mine to the north is haunted."], Actions = ["open_shop"],
        }, client);
        var reply = await npc.TalkAsync("Hello! What do your swords cost?");
        Assert.False(reply.FromFallback, reply.Error);
        Assert.False(string.IsNullOrWhiteSpace(reply.Text));
        Assert.Contains(reply.Emotion, npc.Persona.Emotions);

        var level = await new AiLevelGenerator(client).GenerateAsync(new LevelRequest { Width = 16, Height = 10, Theme = "small crypt", Seed = 1 });
        Assert.True(AiLevelGenerator.Validate(level.Rows, 16, 10).IsValid);
    }

    [LiveFact("BLITZ_TEST_AZURE_ENDPOINT", "BLITZ_TEST_AZURE_KEY")]
    public Task Azure_CompleteAndStream() => CheckClient(Azure());

    [LiveFact("BLITZ_TEST_AZURE_ENDPOINT", "BLITZ_TEST_AZURE_KEY")]
    public Task Azure_NpcAndLevel() => CheckNpcAndLevel(Azure());

    [LiveFact("BLITZ_TEST_ANTHROPIC_KEY")]
    public Task Anthropic_CompleteAndStream() => CheckClient(Anthropic());

    [LiveFact("BLITZ_TEST_ANTHROPIC_KEY")]
    public Task Anthropic_NpcAndLevel() => CheckNpcAndLevel(Anthropic());

    [LiveFact("BLITZ_TEST_DEEPSEEK_KEY")]
    public Task DeepSeek_CompleteAndStream() => CheckClient(DeepSeek());
}
