using System.Text;

namespace Blitz.Net.AI.Llm;

/// <summary>Result of <see cref="AiCodeAssistant.GenerateAsync"/>.</summary>
public sealed class CodeAssistantResult
{
    /// <summary>The C# snippet (contents of the first ```csharp block, or the whole answer if none).</summary>
    public string Code { get; init; } = "";
    /// <summary>Text outside the code block (short explanation).</summary>
    public string Explanation { get; init; } = "";
    public string? Raw { get; init; }
    /// <summary>True when produced offline from a template.</summary>
    public bool FromTemplate { get; init; }
}

/// <summary>
/// Turns a natural-language request ("a top-down ship that shoots asteroids") into a Blitz.Net C# Game/Node
/// snippet. The prompt embeds a compact cheat-sheet of the engine's real public API (<see cref="CheatSheet"/>)
/// so the model uses existing types instead of inventing them. Offline, it returns a commented template.
/// Used by the CLI: <c>blitz ai "..."</c>.
/// </summary>
public sealed class AiCodeAssistant(ILlmClient? client = null)
{
    private static string? _cheatSheet;

    public ILlmClient? Client { get; set; } = client;
    public int MaxTokens { get; set; } = 12000;

    /// <summary>The embedded API cheat-sheet (Markdown).</summary>
    public static string CheatSheet
    {
        get
        {
            if (_cheatSheet != null) return _cheatSheet;
            using var s = typeof(AiCodeAssistant).Assembly.GetManifestResourceStream("Blitz.Net.AI.BlitzApiCheatSheet.md");
            if (s == null) return _cheatSheet = "";
            using var r = new StreamReader(s);
            return _cheatSheet = r.ReadToEnd();
        }
    }

    internal static string SystemPrompt =>
        "You are the Blitz.Net code assistant. Write C# 13 / .NET 10 code for the Blitz.Net 2D engine using ONLY the API in the cheat-sheet below " +
        "(plus the .NET base library). Prefer a Game subclass or Node2D subclasses as appropriate. Keep it self-contained, compilable, " +
        "Native-AOT friendly (no reflection, no dynamic), allocation-free in per-frame code, and commented where non-obvious. " +
        "Answer with one ```csharp code block followed by at most three sentences of explanation.\n\n" + CheatSheet;

    public async Task<CodeAssistantResult> GenerateAsync(string request, CancellationToken ct = default)
    {
        if (Client == null) return Template(request);
        var req = new LlmRequest { MaxTokens = MaxTokens, Temperature = 0.2f };
        req.Messages.Add(ChatMessage.System(SystemPrompt));
        req.Messages.Add(ChatMessage.User(request));
        var resp = await Client.CompleteAsync(req, ct).ConfigureAwait(false);
        return Parse(resp.Text);
    }

    /// <summary>Streams the raw answer (for a live CLI/editor view). Parse the concatenation with <see cref="Parse"/>.</summary>
    public IAsyncEnumerable<string> StreamAsync(string request, CancellationToken ct = default)
    {
        if (Client == null) return One(Template(request).Code);
        var req = new LlmRequest { MaxTokens = MaxTokens, Temperature = 0.2f };
        req.Messages.Add(ChatMessage.System(SystemPrompt));
        req.Messages.Add(ChatMessage.User(request));
        return Client.StreamAsync(req, ct);

        static async IAsyncEnumerable<string> One(string s) { await Task.CompletedTask; yield return s; }
    }

    public static CodeAssistantResult Parse(string raw)
    {
        var code = LlmText.ExtractCodeBlock(raw, "csharp") ?? LlmText.ExtractCodeBlock(raw);
        string explanation = raw;
        if (code != null)
        {
            int start = raw.IndexOf("```", StringComparison.Ordinal);
            int end = raw.IndexOf("```", raw.IndexOf('\n', start) + 1, StringComparison.Ordinal);
            explanation = (raw[..start] + (end >= 0 ? raw[(end + 3)..] : "")).Trim();
        }
        return new CodeAssistantResult { Code = code ?? raw.Trim(), Explanation = code != null ? explanation : "", Raw = raw };
    }

    /// <summary>Offline template: a runnable Game skeleton with the request as a TODO.</summary>
    public static CodeAssistantResult Template(string request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System.Numerics;");
        sb.AppendLine("using Blitz.Net;");
        sb.AppendLine("using Blitz.Net.Graphics;");
        sb.AppendLine("using Blitz.Net.Mathematics;");
        sb.AppendLine();
        sb.AppendLine("// TODO (offline template - configure BLITZ_LLM_PROVIDER for generated code):");
        foreach (var line in request.Split('\n')) sb.Append("// ").AppendLine(line.Trim());
        sb.AppendLine("public sealed class MyGame : Game");
        sb.AppendLine("{");
        sb.AppendLine("    private Vector2 _player = new(320, 180);");
        sb.AppendLine();
        sb.AppendLine("    public MyGame() : base(new GameSettings { Title = \"My Blitz Game\", Width = 640, Height = 360 }) { }");
        sb.AppendLine();
        sb.AppendLine("    protected override void Update(in GameTime time)");
        sb.AppendLine("    {");
        sb.AppendLine("        _player += Input.MoveVector() * 140f * time.Delta;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    protected override void Draw(in GameTime time)");
        sb.AppendLine("    {");
        sb.AppendLine("        Framebuffer.Clear(Color.DarkGray);");
        sb.AppendLine("        Batch.Begin(Framebuffer, Camera.GetViewMatrix());");
        sb.AppendLine("        Batch.FillCircle(_player, 10, Color.Blitz);");
        sb.AppendLine("        Batch.End();");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return new CodeAssistantResult { Code = sb.ToString(), Explanation = "Offline template.", FromTemplate = true };
    }
}
