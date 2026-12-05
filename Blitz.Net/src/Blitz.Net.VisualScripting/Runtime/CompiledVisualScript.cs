using Blitz.Net.Diagnostics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>
/// Base class of scripts generated from <c>*.bvs.json</c> by the Blitz.Net.VisualScripting source generator. The
/// generated subclass turns every instruction into a <c>case</c> of a switch over typed fields (no value boxing, no
/// delegates), and runs on the same machine as the interpreter (<see cref="VisualScriptBase"/>), so both produce
/// identical traces. Native AOT friendly: no reflection, no runtime code generation.
/// </summary>
public abstract class CompiledVisualScript : VisualScriptBase
{
    private int _fnDepth;

    /// <summary>Creates the script node.</summary>
    protected CompiledVisualScript(string? name = null) : base(name) { }

    /// <summary>Overrides the graph's random seed.</summary>
    public int? Seed { get; set; }

    /// <summary>Enters a function call; false (and an error is logged) beyond 64 nested calls.</summary>
    protected bool EnterFunction()
    {
        if (_fnDepth >= 64)
        {
            Log.Error($"Visual script '{Name}': function recursion deeper than 64; call skipped.", "vscript");
            return false;
        }
        _fnDepth++;
        return true;
    }

    /// <summary>Leaves a function call.</summary>
    protected void ExitFunction() => _fnDepth--;

    /// <summary>Resolves a node literal (<c>$self</c>, <c>$parent</c> or a path relative to Self).</summary>
    protected Node? ResolveNode(string literal) => ResolveNodeLiteral(literal);

    /// <inheritdoc/>
    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (SelfPath != ".") w.Write("self", SelfPath);
        if (Seed is { } s) w.Write("seed", s);
    }

    /// <inheritdoc/>
    public override void Load(NodeReader r)
    {
        base.Load(r);
        SelfPath = r.ReadString("self", SelfPath) ?? ".";
        if (r.Has("seed")) Seed = r.ReadInt("seed");
    }
}
