using System.Globalization;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting.Tests;

/// <summary>Deterministic harness: runs a script for N frames in its own tree and records every observable output.</summary>
internal static class Harness
{
    public const float Dt = 1f / 60f;

    public static VsDocument LoadGraph(string file) => VsRuntime.LoadFile(Path.Combine(AppContext.BaseDirectory, "Graphs", file));

    public static (SceneTree Tree, Node2D Root) Host(Node script)
    {
        var root = new Node2D("Root");
        root.AddChild(script);
        return (new SceneTree(root), root);
    }

    public static void Step(SceneTree tree, int frame)
    {
        var t = new GameTime(Dt, frame * (double)Dt, frame);
        tree.FixedUpdate(t);
        tree.Update(t);
    }

    /// <summary>Runs <paramref name="frames"/> frames; one line per frame (transform, variables) plus the trace lines.</summary>
    public static List<string> Record(VisualScriptBase script, int frames)
    {
        script.Trace = [];
        var (tree, _) = Host(script);
        var log = new List<string>();
        for (int f = 0; f < frames; f++)
        {
            Step(tree, f);
            foreach (var line in script.Trace) log.Add($"{f}| {line}");
            script.Trace.Clear();
            var vars = string.Join(" ", script.VariableNames.Select(n => script.TryGetVariable(n, out var v) ? n + "=" + VsOps.Format(v) : n + "=?"));
            log.Add(string.Create(CultureInfo.InvariantCulture, $"{f}# pos={script.Position.X:R},{script.Position.Y:R} rot={script.Rotation:R} {vars} co={script.PendingCoroutines}"));
        }
        return log;
    }

    public static List<string> RunPrints(VsDocument doc, int frames, Action<VisualScriptNode>? setup = null)
    {
        var node = new VisualScriptNode(doc);
        setup?.Invoke(node);
        node.Trace = [];
        var (tree, _) = Host(node);
        var all = new List<string>();
        for (int f = 0; f < frames; f++) { Step(tree, f); all.AddRange(node.Trace); node.Trace.Clear(); }
        return all;
    }
}
