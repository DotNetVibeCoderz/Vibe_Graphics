using System.Net;
using System.Text;
using System.Text.Json;
using Blitz.Net.AI.Llm;
using Blitz.Net.AI.Procedural;

namespace Blitz.Net.AI.Tests;

/// <summary>Records requests and answers with canned responses: no network in unit tests.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request, body));
        return respond(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Sse(string text) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/event-stream") };

    public HttpClient Client() => new(this);
}

public class OpenAIClientTests
{
    private const string OkResponse = """{"id":"x","model":"gpt-5-mini","choices":[{"index":0,"message":{"role":"assistant","content":"Ahoy!"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":3}}""";

    [Fact]
    public async Task Azure_UsesV1Url_ApiKeyHeader_AndMaxCompletionTokens()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(OkResponse));
        var c = OpenAICompatibleClient.ForAzure("https://res.openai.azure.com/", "secret", "gpt-5-mini", h.Client());
        var req = LlmRequest.From("You are a pirate.", "Hi");
        req.MaxTokens = 300; req.JsonMode = true;
        var resp = await c.CompleteAsync(req);

        Assert.Equal("Ahoy!", resp.Text);
        Assert.Equal("stop", resp.FinishReason);
        Assert.Equal(12, resp.InputTokens); Assert.Equal(3, resp.OutputTokens);
        var (msg, body) = h.Requests.Single();
        Assert.Equal("https://res.openai.azure.com/openai/v1/chat/completions", msg.RequestUri!.ToString());
        Assert.Equal("secret", msg.Headers.GetValues("api-key").Single());
        Assert.Null(msg.Headers.Authorization);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("gpt-5-mini", root.GetProperty("model").GetString());
        Assert.Equal(300, root.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(root.TryGetProperty("max_tokens", out _));
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("Hi", root.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task DeepSeek_UsesBearer_MaxTokens_AndTemperature()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(OkResponse));
        var c = OpenAICompatibleClient.ForDeepSeek("k", http: h.Client());
        var req = LlmRequest.From("s", "u"); req.Temperature = 0.4f;
        await c.CompleteAsync(req);
        var (msg, body) = h.Requests.Single();
        Assert.Equal("https://api.deepseek.com/chat/completions", msg.RequestUri!.ToString());
        Assert.Equal("Bearer", msg.Headers.Authorization!.Scheme);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(0.4, doc.RootElement.GetProperty("temperature").GetDouble(), 3);
        Assert.True(doc.RootElement.TryGetProperty("max_tokens", out _));
        Assert.Equal("deepseek-chat", doc.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task RetriesWithoutTemperature_WhenModelRejectsIt_AndRemembers()
    {
        var h = new FakeHandler((_, body) => body.Contains("\"temperature\"")
            ? FakeHandler.Json("""{"error":{"message":"Unsupported value: 'temperature' does not support 0.7 with this model. Only the default (1) value is supported.","type":"invalid_request_error","param":"temperature","code":"unsupported_value"}}""", HttpStatusCode.BadRequest)
            : FakeHandler.Json(OkResponse));
        var c = OpenAICompatibleClient.ForOpenAI("k", "gpt-5-mini", h.Client());
        var req = LlmRequest.From("s", "u"); req.Temperature = 0.7f;
        Assert.Equal("Ahoy!", (await c.CompleteAsync(req)).Text);
        Assert.Equal(2, h.Requests.Count);
        await c.CompleteAsync(req);
        Assert.Equal(3, h.Requests.Count); // remembered: no second failing attempt
    }

    [Fact]
    public async Task SwitchesToMaxCompletionTokens_WhenServerAsks()
    {
        var h = new FakeHandler((_, body) => body.Contains("\"max_tokens\"")
            ? FakeHandler.Json("""{"error":{"message":"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.","code":"unsupported_parameter"}}""", HttpStatusCode.BadRequest)
            : FakeHandler.Json(OkResponse));
        var c = new OpenAICompatibleClient(new OpenAIClientOptions { ApiKey = "k", Model = "my-deployment", TokenParameter = TokenLimitParameter.Auto }, h.Client());
        Assert.Equal("Ahoy!", (await c.CompleteAsync(LlmRequest.From("s", "u"))).Text);
        Assert.Contains("max_completion_tokens", h.Requests[^1].Body);
    }

    [Fact]
    public async Task ErrorsSurfaceAsLlmException_WithoutKey()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"error":{"message":"Incorrect API key provided","type":"invalid_request_error","code":401}}""", HttpStatusCode.Unauthorized));
        var c = OpenAICompatibleClient.ForOpenAI("super-secret-key", http: h.Client());
        var ex = await Assert.ThrowsAsync<LlmException>(() => c.CompleteAsync(LlmRequest.From("s", "u")));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Contains("Incorrect API key", ex.Message);
        Assert.DoesNotContain("super-secret-key", ex.Message);
    }

    [Fact]
    public async Task Streaming_ParsesSseChunks()
    {
        const string sse = "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\"}}]}\n\n" +
                           "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hel\"}}]}\n\n" +
                           ": keep-alive\n\n" +
                           "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"lo\"},\"finish_reason\":\"stop\"}]}\n\n" +
                           "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":5,\"completion_tokens\":2}}\n\n" +
                           "data: [DONE]\n\n";
        var h = new FakeHandler((_, _) => FakeHandler.Sse(sse));
        var c = OpenAICompatibleClient.ForOpenAI("k", http: h.Client());
        var chunks = new List<string>();
        await foreach (var s in c.StreamAsync(LlmRequest.From("s", "u"))) chunks.Add(s);
        Assert.Equal(["Hel", "lo"], chunks);
        using var doc = JsonDocument.Parse(h.Requests.Single().Body);
        Assert.True(doc.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
    }
}

public class AnthropicClientTests
{
    private const string OkResponse = """{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"thinking","thinking":""},{"type":"text","text":"Hello "},{"type":"text","text":"there"}],"stop_reason":"end_turn","usage":{"input_tokens":20,"output_tokens":7}}""";

    [Fact]
    public async Task Request_HasHeaders_SystemField_NoTemperature_AndFallbacks()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(OkResponse));
        var c = new AnthropicClient(new AnthropicClientOptions { ApiKey = "ak", Effort = "low" }, h.Client());
        var req = new LlmRequest { Temperature = 0.9f, MaxTokens = 1234 };
        req.Messages.Add(ChatMessage.System("Be brief."));
        req.Messages.Add(ChatMessage.System("Stay in character."));
        req.Messages.Add(ChatMessage.User("Hi"));
        req.Messages.Add(ChatMessage.User("Anyone there?"));
        var resp = await c.CompleteAsync(req);

        Assert.Equal("Hello there", resp.Text);
        Assert.Equal("end_turn", resp.FinishReason);
        Assert.Equal(20, resp.InputTokens);
        var (msg, body) = h.Requests.Single();
        Assert.Equal("https://api.anthropic.com/v1/messages", msg.RequestUri!.ToString());
        Assert.Equal("ak", msg.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2026-10-21", msg.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(AnthropicClient.FallbackBeta, msg.Headers.GetValues("anthropic-beta").Single());
        Assert.False(msg.Headers.Contains("anthropic-workspace-id"));
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(1234, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("Be brief.\n\nStay in character.", root.GetProperty("system").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength()); // consecutive user messages merged
        Assert.Equal("Hi\n\nAnyone there?", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task OlderApiVersion_SendsTemperature_AndUnsupportedModel_HasNoFallbacks()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(OkResponse));
        var c = new AnthropicClient(new AnthropicClientOptions { ApiKey = "ak", Model = "claude-haiku-4-5", ApiVersion = "2023-06-01", WorkspaceId = "wrk_1" }, h.Client());
        var req = LlmRequest.From("s", "u"); req.Temperature = 0.5f;
        await c.CompleteAsync(req);
        var (msg, body) = h.Requests.Single();
        Assert.False(msg.Headers.Contains("anthropic-beta"));
        Assert.Equal("wrk_1", msg.Headers.GetValues("anthropic-workspace-id").Single());
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(0.5, doc.RootElement.GetProperty("temperature").GetDouble(), 3);
        Assert.False(doc.RootElement.TryGetProperty("fallbacks", out _));
        Assert.Equal(16000, doc.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task TrailingAssistantMessage_IsNotSentAsPrefill()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(OkResponse));
        var c = new AnthropicClient("ak", http: h.Client());
        var req = new LlmRequest();
        req.Messages.Add(ChatMessage.Assistant("Earlier I said hi."));
        await c.CompleteAsync(req);
        using var doc = JsonDocument.Parse(h.Requests.Single().Body);
        var m = doc.RootElement.GetProperty("messages");
        Assert.Equal("user", m[0].GetProperty("role").GetString());
        Assert.Equal("user", m[m.GetArrayLength() - 1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Refusal_IsReported()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"type":"message","content":[],"stop_reason":"refusal","usage":{"input_tokens":1,"output_tokens":0}}"""));
        var r = await new AnthropicClient("ak", http: h.Client()).CompleteAsync(LlmRequest.From("s", "u"));
        Assert.True(r.IsRefusal);
        Assert.Equal("", r.Text);
    }

    [Fact]
    public async Task Errors_AreParsed()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", HttpStatusCode.Unauthorized));
        var ex = await Assert.ThrowsAsync<LlmException>(() => new AnthropicClient("ak", http: h.Client()).CompleteAsync(LlmRequest.From("s", "u")));
        Assert.Contains("authentication_error", ex.Message);
    }

    [Fact]
    public async Task Streaming_ParsesTextDeltas_AndSkipsThinking()
    {
        const string sse =
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"m\",\"type\":\"message\",\"model\":\"claude-opus-5-5\",\"content\":[],\"usage\":{\"input_tokens\":3,\"output_tokens\":1}}}\n\n" +
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"\"}}\n\n" +
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n" +
            "event: ping\ndata: {\"type\":\"ping\"}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hi \"}}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"traveller\"}}\n\n" +
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":1}\n\n" +
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":12}}\n\n" +
            "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";
        var h = new FakeHandler((_, _) => FakeHandler.Sse(sse));
        var c = new AnthropicClient("ak", http: h.Client());
        Assert.Equal("Hi traveller", await c.StreamToStringAsync(LlmRequest.From("s", "u")));
        Assert.Contains("\"stream\":true", h.Requests.Single().Body);
    }

    [Fact]
    public async Task StreamError_Throws()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Sse("event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}\n\n"));
        await Assert.ThrowsAsync<LlmException>(() => new AnthropicClient("ak", http: h.Client()).StreamToStringAsync(LlmRequest.From("s", "u")));
    }
}

public class LlmFactoryAndTextTests
{
    [Fact]
    public void Factory_CreatesProviders()
    {
        Assert.Null(LlmClientFactory.Create(null, null, null, null));
        Assert.Null(LlmClientFactory.Create("none", null, "k", null));
        Assert.Null(LlmClientFactory.Create("anthropic", null, null, null));
        Assert.Null(LlmClientFactory.Create("azure", null, "k", "m")); // needs endpoint
        var a = LlmClientFactory.Create("anthropic", null, "k", "claude-sonnet-5-5");
        Assert.IsType<AnthropicClient>(a); Assert.Equal("claude-sonnet-5-5", a!.Model);
        Assert.Equal("claude-opus-5-5", LlmClientFactory.Create("claude", null, "k", null)!.Model);
        var z = (OpenAICompatibleClient)LlmClientFactory.Create("azure", "https://x.openai.azure.com", "k", "gpt-5-mini")!;
        Assert.Equal("https://x.openai.azure.com/openai/v1/chat/completions", z.RequestUrl);
        Assert.Equal(ApiKeyHeaderStyle.ApiKeyHeader, z.Options.AuthStyle);
        var d = (OpenAICompatibleClient)LlmClientFactory.Create("DeepSeek", null, "k", null)!;
        Assert.Equal("deepseek", d.Provider);
        var o = (OpenAICompatibleClient)LlmClientFactory.Create("compatible", "http://localhost:11434/v1", null, "llama3")!;
        Assert.Equal("http://localhost:11434/v1/chat/completions", o.RequestUrl);
        Assert.Throws<ArgumentException>(() => LlmClientFactory.Create("bogus", null, "k", null));
    }

    [Fact]
    public void ExtractJson_HandlesFencesProseAndBracesInStrings()
    {
        Assert.Equal("""{"a":"}{"}""", LlmText.ExtractJsonObject("Sure! ```json\n{\"a\":\"}{\"}\n``` done"));
        Assert.Null(LlmText.ExtractJsonObject("no json here"));
        Assert.Equal("{\"b\":1}", LlmText.ExtractJsonObject("{broken {\"b\":1}"));
        Assert.Equal("var x = 1;", LlmText.ExtractCodeBlock("Here:\n```csharp\nvar x = 1;\n```\nok", "csharp"));
    }

    [Fact]
    public async Task SseReader_HandlesMultilineData()
    {
        var ms = new MemoryStream(Encoding.UTF8.GetBytes("event: a\ndata: line1\ndata: line2\n\ndata: x"));
        var list = new List<(string?, string)>();
        await foreach (var e in SseReader.ReadAsync(ms)) list.Add(e);
        Assert.Equal([("a", "line1\nline2"), (null, "x")], list);
    }
}

public class DialogueTests
{
    private static NpcPersona Mara() => new()
    {
        Name = "Mara", Role = "innkeeper of the Rusty Mug", Personality = "warm but nosy",
        Facts = ["The mill burned down last week.", "A stranger in a red cloak rented the attic."],
        Actions = ["open_shop", "give_quest"],
    };

    [Fact]
    public async Task Offline_UsesScriptedTree()
    {
        var npc = new NpcAgent(Mara());
        var r1 = await npc.TalkAsync("Hello");
        Assert.True(r1.FromFallback);
        Assert.Contains("Mara", r1.Text);
        var r2 = await npc.TalkAsync("Any news?");
        Assert.Equal("The mill burned down last week.", r2.Text);
        var r3 = await npc.TalkAsync("Tell me more");
        Assert.Contains("red cloak", r3.Text);
        var r4 = await npc.TalkAsync("bye");
        Assert.Equal("Safe travels.", r4.Text);
        Assert.Equal(8, npc.Memory.Turns.Count);
    }

    [Fact]
    public async Task Online_ParsesStructuredReply_AndInjectsContext()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"choices":[{"message":{"role":"assistant","content":"{\"say\":\"Rooms are 5 gold.\",\"emotion\":\"Happy\",\"action\":\"open_shop\",\"tags\":[\"shop\"]}"},"finish_reason":"stop"}]}"""));
        var client = OpenAICompatibleClient.ForOpenAI("k", http: h.Client());
        var system = new DialogueSystem(client);
        system.World.Set("time_of_day", "night");
        var npc = system.Add(Mara());
        npc.State.Set("mood", "tired");
        NpcReply? seen = null;
        system.Replied += (_, r) => seen = r;
        var reply = await system.TalkAsync("mara", "How much is a room?");
        Assert.False(reply.FromFallback);
        Assert.Equal("Rooms are 5 gold.", reply.Text);
        Assert.Equal("happy", reply.Emotion);
        Assert.Equal("open_shop", reply.Action);
        Assert.Equal(["shop"], reply.Tags);
        Assert.Same(reply, seen);
        var body = h.Requests.Single().Body;
        Assert.Contains("time_of_day: night", body);
        Assert.Contains("mood: tired", body);
        Assert.Contains("The mill burned down", body);
    }

    [Fact]
    public void ParseReply_PlainTextWithInlineTags_AndFiltersUnknowns()
    {
        var r = NpcAgent.ParseReply("Get out of my inn! [emotion: angry] [action: attack]", Mara());
        Assert.Equal("Get out of my inn!", r.Text);
        Assert.Equal("angry", r.Emotion);
        Assert.Null(r.Action); // not an allowed action
        var j = NpcAgent.ParseReply("```json\n{\"say\":\"Hm.\",\"emotion\":\"bored\",\"action\":null}\n```", Mara());
        Assert.Equal("Hm.", j.Text);
        Assert.Equal("neutral", j.Emotion);
        Assert.Null(j.Action);
    }

    [Fact]
    public async Task ProviderFailure_FallsBack()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"error":{"message":"boom"}}""", HttpStatusCode.InternalServerError));
        var npc = new NpcAgent(Mara(), OpenAICompatibleClient.ForOpenAI("k", http: h.Client()));
        var r = await npc.TalkAsync("hello");
        Assert.True(r.FromFallback);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Memory_TrimsToBudget_WithExtractiveSummary()
    {
        var mem = new ConversationMemory { TokenBudget = 60, KeepRecentTurns = 2 };
        for (int i = 0; i < 10; i++)
        {
            mem.Add(ChatMessage.User($"Question number {i} about the dragon in the northern mountains?"));
            mem.Add(ChatMessage.Assistant($"Answer {i}. The dragon sleeps under the old tower."));
        }
        Assert.True(await mem.TrimAsync(null, "Mara"));
        Assert.Equal(2, mem.Turns.Count);
        Assert.Contains("Player said: Question number 8", mem.Summary);
        Assert.Contains("Mara said: Answer 8.", mem.Summary);
    }

    [Fact]
    public async Task Memory_UsesLlmSummary_WhenAvailable()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"choices":[{"message":{"role":"assistant","content":"Player asked about the dragon."},"finish_reason":"stop"}]}"""));
        var mem = new ConversationMemory { TokenBudget = 30, KeepRecentTurns = 2 };
        for (int i = 0; i < 6; i++) mem.Add(ChatMessage.User("A fairly long message about many interesting things " + i));
        await mem.TrimAsync(OpenAICompatibleClient.ForOpenAI("k", http: h.Client()), "Mara");
        Assert.Equal("Player asked about the dragon.", mem.Summary);
    }
}

public class LevelGeneratorTests
{
    private static string Wrap(IEnumerable<string> rows) =>
        JsonSerializer.Serialize(new Dictionary<string, object> { ["choices"] = new[] { new Dictionary<string, object> { ["message"] = new Dictionary<string, string> { ["role"] = "assistant", ["content"] = "{\"legend\":{\"#\":\"wall\"},\"rows\":" + JsonSerializer.Serialize(rows.ToArray()) + "}" }, ["finish_reason"] = "stop" } } });

    private static readonly string[] Valid =
    [
        "##########",
        "#S...#..T#",
        "#.##.#.#.#",
        "#.M......#",
        "#......#E#",
        "##########",
    ];

    [Fact]
    public async Task ValidLlmLayout_IsAccepted()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json(Wrap(Valid)));
        var gen = new AiLevelGenerator(OpenAICompatibleClient.ForOpenAI("k", http: h.Client()));
        var level = await gen.GenerateAsync(new LevelRequest { Width = 10, Height = 6, Theme = "crypt" });
        Assert.Equal(LevelSource.Llm, level.Source);
        Assert.Equal(Valid, level.Rows);
        Assert.Equal(new Blitz.Net.Navigation.GridPoint(1, 1), level.Spawn);
        Assert.Contains("crypt", h.Requests.Single().Body);
    }

    [Fact]
    public void Validate_FindsProblems()
    {
        Assert.True(AiLevelGenerator.Validate(Valid, 10, 6).IsValid);
        var v = AiLevelGenerator.Validate(["#####", "#S.?#", "#####"], 5, 4);
        Assert.Contains(v.Errors, e => e.Contains("rows"));
        Assert.Contains(v.Errors, e => e.Contains("unknown"));
        Assert.Contains(v.Errors, e => e.Contains("'E'"));
        var disconnected = AiLevelGenerator.Validate(["#######", "#S.#.E#", "#######"], 7, 3);
        Assert.Contains(disconnected.Errors, e => e.Contains("unreachable"));
    }

    [Fact]
    public async Task BrokenLlmLayout_IsRepaired()
    {
        string[] broken =
        [
            "##########",
            "#S...#...",       // short row
            "#.##.##.?#",      // unknown char
            "#....#...#",      // right part disconnected
            "#....#..##",
            "##########",
        ];
        var h = new FakeHandler((_, _) => FakeHandler.Json(Wrap(broken)));
        var gen = new AiLevelGenerator(OpenAICompatibleClient.ForOpenAI("k", http: h.Client()));
        var level = await gen.GenerateAsync(new LevelRequest { Width = 10, Height = 6, Seed = 3 });
        Assert.Equal(LevelSource.LlmRepaired, level.Source);
        Assert.NotEmpty(level.Issues);
        Assert.True(AiLevelGenerator.Validate(level.Rows, 10, 6).IsValid, string.Join("\n", level.Rows));
    }

    [Fact]
    public async Task GarbageOutput_FallsBackToProcedural()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"choices":[{"message":{"role":"assistant","content":"I cannot draw maps, sorry."},"finish_reason":"stop"}]}"""));
        var gen = new AiLevelGenerator(OpenAICompatibleClient.ForOpenAI("k", http: h.Client()));
        var level = await gen.GenerateAsync(new LevelRequest { Width = 30, Height = 20, Theme = "goblin cave", Seed = 5 });
        Assert.Equal(LevelSource.Procedural, level.Source);
        Assert.Equal(2, h.Requests.Count); // retried once with feedback
        Assert.Contains("rejected", h.Requests[1].Body);
        Assert.True(AiLevelGenerator.Validate(level.Rows, 30, 20).IsValid);
    }

    [Theory]
    [InlineData("dungeon")]
    [InlineData("ice cave")]
    [InlineData("haunted forest")]
    public async Task Offline_IsDeterministicAndValid(string theme)
    {
        var gen = new AiLevelGenerator();
        for (int seed = 0; seed < 15; seed++)
        {
            var req = new LevelRequest { Width = 40, Height = 24, Theme = theme, Seed = seed, Difficulty = 3 };
            var a = await gen.GenerateAsync(req);
            var b = await gen.GenerateAsync(req);
            Assert.Equal(LevelSource.Procedural, a.Source);
            Assert.Equal(a.Rows, b.Rows);
            Assert.True(AiLevelGenerator.Validate(a.Rows, 40, 24).IsValid, theme + " " + seed + "\n" + string.Join("\n", a.Rows));
        }
    }
}

public class AssistantAndPromptTests
{
    [Fact]
    public void CheatSheet_IsEmbedded_AndMentionsRealApi()
    {
        var cs = AiCodeAssistant.CheatSheet;
        Assert.Contains("SpriteBatch", cs);
        Assert.Contains("protected virtual void Initialize()", cs);
        Assert.Contains("NavGrid", cs);
    }

    [Fact]
    public async Task Offline_ReturnsTemplate()
    {
        var r = await new AiCodeAssistant().GenerateAsync("a spaceship that shoots");
        Assert.True(r.FromTemplate);
        Assert.Contains("class MyGame : Game", r.Code);
        Assert.Contains("a spaceship that shoots", r.Code);
    }

    [Fact]
    public async Task Online_ExtractsCodeBlock_AndSendsCheatSheet()
    {
        var h = new FakeHandler((_, _) => FakeHandler.Json("""{"choices":[{"message":{"role":"assistant","content":"```csharp\nclass A : Game {}\n```\nA tiny game."},"finish_reason":"stop"}]}"""));
        var r = await new AiCodeAssistant(OpenAICompatibleClient.ForOpenAI("k", http: h.Client())).GenerateAsync("tiny game");
        Assert.Equal("class A : Game {}", r.Code);
        Assert.Equal("A tiny game.", r.Explanation);
        Assert.Contains("SpriteBatch", h.Requests.Single().Body);
    }

    [Fact]
    public void AssetPrompts_ProduceConsistentStyledPrompts()
    {
        var p = new AiAssetPrompts(AssetStyle.PixelArt16);
        var sheet = p.SpriteSheet("knight", ["idle", "walk", "attack"], 6, 64);
        Assert.Equal(384, sheet.Width); Assert.Equal(192, sheet.Height);
        Assert.Contains("6 columns x 3 rows", sheet.Prompt);
        Assert.Contains("transparent", sheet.Prompt);
        Assert.True(sheet.TransparentBackground);
        var tile = p.Tile("mossy cobblestone");
        Assert.Contains("seamless", tile.Prompt);
        Assert.Contains("16-bit pixel art", tile.Prompt);
        Assert.Equal(4, p.ParallaxLayers("misty forest").Count);
        Assert.Contains("anti-aliasing", p.Icon("potion").NegativePrompt);
        Assert.Contains("Row 2: walk", sheet.Prompt);
        Assert.Contains("seamlessly", p.Tileset("castle", ["floor", "wall"]).Prompt);
    }
}
