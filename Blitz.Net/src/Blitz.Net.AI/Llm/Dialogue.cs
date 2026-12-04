using System.Text;
using System.Text.Json;

namespace Blitz.Net.AI.Llm;

/// <summary>Who an NPC is: injected into the system prompt.</summary>
public sealed class NpcPersona
{
    public string Name { get; set; } = "Stranger";
    /// <summary>Role in the world, e.g. "blacksmith of Oakvale".</summary>
    public string Role { get; set; } = "villager";
    public string Personality { get; set; } = "friendly and curious";
    /// <summary>Optional voice notes, e.g. "short sentences, old-fashioned words".</summary>
    public string? SpeakingStyle { get; set; }
    /// <summary>Things the NPC knows and may reveal. The model is told not to invent other facts.</summary>
    public List<string> Facts { get; set; } = new();
    /// <summary>Emotion tags the game can animate. Parsed emotions outside this list become "neutral".</summary>
    public List<string> Emotions { get; set; } = ["neutral", "happy", "sad", "angry", "afraid", "surprised", "suspicious"];
    /// <summary>Optional game actions the NPC may trigger (e.g. "open_shop", "give_quest"). Others are dropped.</summary>
    public List<string> Actions { get; set; } = new();
    /// <summary>Upper bound on reply length in sentences.</summary>
    public int MaxSentences { get; set; } = 3;
}

/// <summary>
/// Live game facts injected into prompts ("time_of_day: night", "player_gold: 12"). Set values from game code;
/// the dialogue system snapshots them per request. Sorted by key so prompts are stable (cache-friendly).
/// </summary>
public sealed class GameStateContext
{
    private readonly SortedDictionary<string, string> _values = new(StringComparer.Ordinal);
    public void Set(string key, object? value) { if (value == null) _values.Remove(key); else _values[key] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""; }
    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;
    public bool Remove(string key) => _values.Remove(key);
    public int Count => _values.Count;
    public IEnumerable<KeyValuePair<string, string>> Values => _values;

    public string Render()
    {
        var sb = new StringBuilder();
        foreach (var (k, v) in _values) sb.Append("- ").Append(k).Append(": ").Append(v).Append('\n');
        return sb.ToString();
    }
}

/// <summary>
/// Conversation memory with a token budget. When the history exceeds <see cref="TokenBudget"/>, the oldest
/// turns are folded into a running <see cref="Summary"/> — by the LLM when a client is available, otherwise
/// by a cheap extractive summary — keeping the last <see cref="KeepRecentTurns"/> messages verbatim.
/// </summary>
public sealed class ConversationMemory
{
    private readonly List<ChatMessage> _turns = new();

    public int TokenBudget { get; set; } = 1200;
    public int KeepRecentTurns { get; set; } = 6;
    public string Summary { get; set; } = "";
    public IReadOnlyList<ChatMessage> Turns => _turns;
    public int EstimatedTokens
    {
        get { int t = LlmText.EstimateTokens(Summary); foreach (var m in _turns) t += LlmText.EstimateTokens(m.Content) + 4; return t; }
    }

    public void Add(ChatMessage message) => _turns.Add(message);
    public void Clear() { _turns.Clear(); Summary = ""; }

    /// <summary>Trims to the budget. Returns true when something was summarised.</summary>
    public async Task<bool> TrimAsync(ILlmClient? summariser, string npcName, CancellationToken ct = default)
    {
        if (EstimatedTokens <= TokenBudget || _turns.Count <= KeepRecentTurns) return false;
        int take = Math.Max(2, _turns.Count - KeepRecentTurns);
        var old = _turns.GetRange(0, take);
        _turns.RemoveRange(0, take);

        var transcript = new StringBuilder();
        foreach (var m in old) transcript.Append(m.Role == ChatRole.User ? "Player" : npcName).Append(": ").Append(m.Content).Append('\n');

        string? summary = null;
        if (summariser != null)
        {
            try
            {
                var req = LlmRequest.From(
                    "You compress game dialogue into memory notes. Keep names, promises, quests, prices, secrets revealed and the player's attitude. Max 80 words. Plain text.",
                    (Summary.Length > 0 ? "Earlier notes: " + Summary + "\n\n" : "") + "New dialogue:\n" + transcript);
                req.MaxTokens = 2000;
                summary = (await summariser.CompleteAsync(req, ct).ConfigureAwait(false)).Text.Trim();
            }
            catch (Exception e) when (e is LlmException or HttpRequestException or TaskCanceledException) { summary = null; }
        }
        bool merged = !string.IsNullOrEmpty(summary); // the LLM summary already includes the earlier notes
        if (!merged) summary = ExtractiveSummary(old, npcName);
        Summary = merged || Summary.Length == 0 ? summary! : Summary + " " + summary;
        // keep the summary itself bounded
        int maxChars = Math.Max(200, TokenBudget * 2);
        if (Summary.Length > maxChars) Summary = Summary[^maxChars..];
        return true;
    }

    private static string ExtractiveSummary(List<ChatMessage> old, string npcName)
    {
        var sb = new StringBuilder();
        foreach (var m in old)
        {
            string first = FirstSentence(m.Content);
            sb.Append(m.Role == ChatRole.User ? "Player said: " : npcName + " said: ").Append(first).Append(' ');
        }
        return sb.ToString().Trim();

        static string FirstSentence(string s)
        {
            int i = s.IndexOfAny(['.', '!', '?']);
            string r = i >= 0 ? s[..(i + 1)] : s;
            return r.Length > 100 ? r[..100] + "…" : r;
        }
    }
}

/// <summary>A parsed NPC reply.</summary>
public sealed class NpcReply
{
    public string Text { get; init; } = "";
    public string Emotion { get; init; } = "neutral";
    /// <summary>Game action requested by the NPC (one of <see cref="NpcPersona.Actions"/>), or null.</summary>
    public string? Action { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>True when the scripted <see cref="DialogueTree"/> answered (offline or LLM failure).</summary>
    public bool FromFallback { get; init; }
    /// <summary>Raw model output (for debugging), or null for fallback replies.</summary>
    public string? Raw { get; init; }
    /// <summary>Error that triggered the fallback, if any.</summary>
    public string? Error { get; init; }
}

/// <summary>
/// Scripted dialogue used when no LLM is configured (or a call fails). Nodes have text, an emotion and options
/// matched by keywords in the player's line.
/// <code>
/// var tree = new DialogueTree("start");
/// tree.Node("start", "Welcome to my forge!", "happy").Option("prices", "price", "cost", "buy");
/// tree.Node("prices", "Swords are 30 gold.", action: "open_shop").Option("start", "bye");
/// </code>
/// </summary>
public sealed class DialogueTree(string startId = "start")
{
    public sealed class DialogueNode(string id, string text, string emotion, string? action)
    {
        public string Id { get; } = id;
        public string Text { get; set; } = text;
        public string Emotion { get; set; } = emotion;
        public string? Action { get; set; } = action;
        public List<(string Target, string[] Keywords)> Options { get; } = new();

        /// <summary>Adds an option leading to <paramref name="target"/> when the player's line contains any keyword.</summary>
        public DialogueNode Option(string target, params string[] keywords) { Options.Add((target, keywords)); return this; }
    }

    private readonly Dictionary<string, DialogueNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private int _defaultIndex;

    public string StartId { get; } = startId;
    public string? CurrentId { get; private set; }
    /// <summary>Lines used when nothing matches (cycled).</summary>
    public List<string> DefaultLines { get; } = ["Hmm, I'm not sure what you mean.", "Could you say that another way?"];
    /// <summary>Global options checked when the current node has no match (e.g. "bye" from anywhere).</summary>
    public List<(string Target, string[] Keywords)> GlobalOptions { get; } = new();

    public DialogueNode Node(string id, string text, string emotion = "neutral", string? action = null)
    {
        var n = new DialogueNode(id, text, emotion, action);
        _nodes[id] = n;
        return n;
    }

    public DialogueTree Global(string target, params string[] keywords) { GlobalOptions.Add((target, keywords)); return this; }

    public void Reset() => CurrentId = null;

    public NpcReply Respond(string playerLine)
    {
        if (CurrentId == null || !_nodes.ContainsKey(CurrentId))
        {
            CurrentId = StartId;
            // a first line may already ask about something specific
            if (TryMatch(_nodes.GetValueOrDefault(StartId)?.Options, playerLine, out var first)) CurrentId = first;
            return Say(CurrentId);
        }
        if (TryMatch(_nodes[CurrentId].Options, playerLine, out var target) || TryMatch(GlobalOptions, playerLine, out target))
        {
            CurrentId = target;
            return Say(target);
        }
        string line = DefaultLines.Count > 0 ? DefaultLines[_defaultIndex++ % DefaultLines.Count] : "...";
        return new NpcReply { Text = line, Emotion = "neutral", FromFallback = true };
    }

    private NpcReply Say(string id) => _nodes.TryGetValue(id, out var n)
        ? new NpcReply { Text = n.Text, Emotion = n.Emotion, Action = n.Action, FromFallback = true }
        : new NpcReply { Text = "...", FromFallback = true };

    private static bool TryMatch(List<(string Target, string[] Keywords)>? options, string line, out string target)
    {
        target = "";
        if (options == null || string.IsNullOrWhiteSpace(line)) return false;
        foreach (var (t, kws) in options)
            foreach (var k in kws)
                if (line.Contains(k, StringComparison.OrdinalIgnoreCase)) { target = t; return true; }
        return false;
    }
}

/// <summary>
/// An LLM-driven NPC: persona + memory + game-state context, structured replies (text, emotion, action, tags)
/// and an offline <see cref="DialogueTree"/> fallback.
/// <code>
/// var npc = new NpcAgent(new NpcPersona { Name = "Mara", Role = "innkeeper", Facts = { "The mill burned last week." } }, LlmClientFactory.FromEnvironment());
/// npc.State.Set("time_of_day", "night");
/// NpcReply r = await npc.TalkAsync("Any news?");
/// show(r.Text); animate(r.Emotion);
/// </code>
/// </summary>
public sealed class NpcAgent
{
    public NpcAgent(NpcPersona persona, ILlmClient? client = null, DialogueTree? fallback = null, GameStateContext? sharedState = null)
    {
        Persona = persona;
        Client = client;
        Fallback = fallback ?? DefaultTree(persona);
        WorldState = sharedState;
    }

    public NpcPersona Persona { get; }
    public ILlmClient? Client { get; set; }
    public DialogueTree Fallback { get; set; }
    public ConversationMemory Memory { get; } = new();
    /// <summary>NPC-specific state (mood, quest stage...).</summary>
    public GameStateContext State { get; } = new();
    /// <summary>Shared world state (set by <see cref="DialogueSystem"/>).</summary>
    public GameStateContext? WorldState { get; set; }
    public float Temperature { get; set; } = 0.8f;
    public int MaxTokens { get; set; } = 2000;
    /// <summary>Summarise old memory with the LLM (costs a request) instead of extractively.</summary>
    public bool SummariseWithLlm { get; set; } = true;

    public bool IsOnline => Client != null;

    /// <summary>The system prompt sent with each request (useful for debugging/tuning).</summary>
    public string BuildSystemPrompt()
    {
        var p = Persona;
        var sb = new StringBuilder();
        sb.Append("You are ").Append(p.Name).Append(", ").Append(p.Role).Append(", a character in a video game.\n");
        sb.Append("Personality: ").Append(p.Personality).Append('\n');
        if (!string.IsNullOrWhiteSpace(p.SpeakingStyle)) sb.Append("Speaking style: ").Append(p.SpeakingStyle).Append('\n');
        if (p.Facts.Count > 0)
        {
            sb.Append("What you know (do not invent other facts; if asked about something else, answer in character that you don't know):\n");
            foreach (var f in p.Facts) sb.Append("- ").Append(f).Append('\n');
        }
        if (WorldState is { Count: > 0 }) sb.Append("Current world state:\n").Append(WorldState.Render());
        if (State.Count > 0) sb.Append("Your current state:\n").Append(State.Render());
        if (Memory.Summary.Length > 0) sb.Append("Memory of earlier conversation: ").Append(Memory.Summary).Append('\n');
        sb.Append("Rules: stay in character; never mention being an AI or a language model; reply in at most ").Append(p.MaxSentences).Append(" sentences.\n");
        sb.Append("Reply ONLY with a JSON object: {\"say\": string, \"emotion\": one of [").Append(string.Join(", ", p.Emotions.Select(e => '"' + e + '"'))).Append("], ");
        sb.Append("\"action\": ").Append(p.Actions.Count > 0 ? "null or one of [" + string.Join(", ", p.Actions.Select(a => '"' + a + '"')) + "]" : "null").Append(", ");
        sb.Append("\"tags\": array of short strings (topics, e.g. \"quest\", \"rumor\")}.");
        return sb.ToString();
    }

    /// <summary>Gets the NPC's reply to <paramref name="playerLine"/>. Never throws for provider errors: it falls back to the scripted tree.</summary>
    public async Task<NpcReply> TalkAsync(string playerLine, CancellationToken ct = default)
    {
        if (Client == null) return Remember(playerLine, Fallback.Respond(playerLine));

        var req = new LlmRequest { Temperature = Temperature, MaxTokens = MaxTokens, JsonMode = true };
        req.Messages.Add(ChatMessage.System(BuildSystemPrompt()));
        req.Messages.AddRange(Memory.Turns);
        req.Messages.Add(ChatMessage.User(playerLine));
        NpcReply reply;
        try
        {
            var resp = await Client.CompleteAsync(req, ct).ConfigureAwait(false);
            if (resp.IsRefusal || string.IsNullOrWhiteSpace(resp.Text))
                reply = FallbackReply(playerLine, resp.IsRefusal ? "refusal" : "empty response");
            else
                reply = ParseReply(resp.Text, Persona);
        }
        catch (Exception e) when ((e is LlmException || e is HttpRequestException || e is TaskCanceledException) && !ct.IsCancellationRequested)
        {
            reply = FallbackReply(playerLine, e.Message);
        }
        Remember(playerLine, reply);
        await Memory.TrimAsync(SummariseWithLlm ? Client : null, Persona.Name, ct).ConfigureAwait(false);
        return reply;
    }

    private NpcReply FallbackReply(string playerLine, string error)
    {
        var f = Fallback.Respond(playerLine);
        return new NpcReply { Text = f.Text, Emotion = f.Emotion, Action = f.Action, FromFallback = true, Error = error };
    }

    private NpcReply Remember(string playerLine, NpcReply reply)
    {
        Memory.Add(ChatMessage.User(playerLine));
        Memory.Add(ChatMessage.Assistant(reply.Raw != null ? JsonReply(reply) : reply.Text));
        return reply;
    }

    // Re-serialise the parsed reply so memory holds clean JSON in the format we ask for.
    private static string JsonReply(NpcReply r)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("say", r.Text);
            w.WriteString("emotion", r.Emotion);
            if (r.Action != null) w.WriteString("action", r.Action); else w.WriteNull("action");
            w.WriteStartArray("tags");
            foreach (var t in r.Tags) w.WriteStringValue(t);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Parses model output into a reply. Accepts the JSON format (also inside prose/code fences) and falls back
    /// to plain text with optional inline tags such as <c>[emotion: happy]</c> or <c>[action: open_shop]</c>.
    /// </summary>
    public static NpcReply ParseReply(string raw, NpcPersona persona)
    {
        string text = raw.Trim();
        string? emotion = null, action = null;
        var tags = new List<string>();

        var json = LlmText.ExtractJsonObject(text);
        bool parsed = false;
        if (json != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (TryString(root, "say", out var say) || TryString(root, "text", out say) || TryString(root, "dialogue", out say))
                {
                    text = say; parsed = true;
                    if (TryString(root, "emotion", out var em)) emotion = em;
                    if (TryString(root, "action", out var ac)) action = ac;
                    if (root.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                        foreach (var t in tg.EnumerateArray()) if (t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } s) tags.Add(s);
                }
            }
            catch (JsonException) { }
        }
        if (!parsed)
        {
            // inline [key: value] tags
            var sb = new StringBuilder();
            int i = 0;
            while (i < text.Length)
            {
                int open = text.IndexOf('[', i);
                if (open < 0) { sb.Append(text, i, text.Length - i); break; }
                int close = text.IndexOf(']', open);
                if (close < 0) { sb.Append(text, i, text.Length - i); break; }
                sb.Append(text, i, open - i);
                string inner = text[(open + 1)..close];
                int colon = inner.IndexOf(':');
                if (colon > 0)
                {
                    string key = inner[..colon].Trim().ToLowerInvariant(), val = inner[(colon + 1)..].Trim();
                    if (key == "emotion") emotion = val; else if (key == "action") action = val; else if (key == "tag") tags.Add(val);
                    else sb.Append(text, open, close - open + 1);
                }
                else sb.Append(text, open, close - open + 1);
                i = close + 1;
            }
            text = sb.ToString().Trim();
        }

        emotion = emotion?.Trim().ToLowerInvariant();
        if (emotion == null || (persona.Emotions.Count > 0 && !persona.Emotions.Contains(emotion, StringComparer.OrdinalIgnoreCase))) emotion = "neutral";
        if (action != null && (action.Length == 0 || action.Equals("null", StringComparison.OrdinalIgnoreCase) || (persona.Actions.Count > 0 && !persona.Actions.Contains(action, StringComparer.OrdinalIgnoreCase)) || persona.Actions.Count == 0)) action = null;
        return new NpcReply { Text = text, Emotion = emotion, Action = action, Tags = tags, Raw = raw };

        static bool TryString(JsonElement e, string name, out string value)
        {
            value = "";
            if (e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String) { value = p.GetString() ?? ""; return true; }
            return false;
        }
    }

    private static DialogueTree DefaultTree(NpcPersona p)
    {
        var t = new DialogueTree();
        var start = t.Node("start", $"Greetings, traveller. I am {p.Name}, {p.Role}.");
        if (p.Facts.Count > 0)
        {
            start.Option("news", "news", "rumor", "rumour", "know", "tell", "what");
            t.Node("news", p.Facts[0]).Option("more", "more", "else", "other").Option("bye", "bye", "farewell");
            t.Node("more", p.Facts.Count > 1 ? p.Facts[1] : "That's all I know.").Option("bye", "bye", "farewell");
        }
        t.Node("bye", "Safe travels.", "happy").Option("start", "hello", "hi", "hey");
        t.Global("bye", "bye", "farewell", "goodbye");
        return t;
    }
}

/// <summary>
/// Owns the NPCs of a scene, the shared LLM client and the shared world state.
/// <code>
/// var dialogue = new DialogueSystem(LlmClientFactory.FromEnvironment());
/// dialogue.World.Set("weather", "storm");
/// dialogue.Add(new NpcPersona { Name = "Mara", Role = "innkeeper" });
/// var reply = await dialogue.TalkAsync("Mara", "Hello!");
/// </code>
/// </summary>
public sealed class DialogueSystem(ILlmClient? client = null)
{
    private readonly Dictionary<string, NpcAgent> _npcs = new(StringComparer.OrdinalIgnoreCase);

    public ILlmClient? Client { get; set; } = client;
    public GameStateContext World { get; } = new();
    public IReadOnlyCollection<NpcAgent> Npcs => _npcs.Values;
    public bool IsOnline => Client != null;

    /// <summary>Raised after every reply (UI, voice-over, quest triggers).</summary>
    public event Action<NpcAgent, NpcReply>? Replied;

    public NpcAgent Add(NpcPersona persona, DialogueTree? fallback = null)
    {
        var npc = new NpcAgent(persona, Client, fallback, World);
        _npcs[persona.Name] = npc;
        return npc;
    }

    public NpcAgent? Get(string name) => _npcs.GetValueOrDefault(name);

    public async Task<NpcReply> TalkAsync(string npcName, string playerLine, CancellationToken ct = default)
    {
        var npc = Get(npcName) ?? throw new KeyNotFoundException($"No NPC named '{npcName}'.");
        npc.Client = Client;
        var reply = await npc.TalkAsync(playerLine, ct).ConfigureAwait(false);
        Replied?.Invoke(npc, reply);
        return reply;
    }
}
