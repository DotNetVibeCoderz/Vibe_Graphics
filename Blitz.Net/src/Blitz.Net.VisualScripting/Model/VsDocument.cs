// Shared source: compiled into Blitz.Net.VisualScripting (net10.0) and Blitz.Net.VisualScripting.Generator
// (netstandard2.0). Keep it free of APIs newer than netstandard2.0 and of engine types.
using System.Collections.Generic;

namespace Blitz.Net.VisualScripting
{
    /// <summary>
    /// A visual script file (<c>*.bvs.json</c>): typed variables, the event graph and any number of functions.
    /// Literal values (variable initial values, unconnected input pins, node properties) are stored as invariant
    /// strings so the same file reads identically in the runtime (System.Text.Json) and in the source generator.
    /// </summary>
    public sealed class VsDocument
    {
        /// <summary>Format marker, always <c>blitz.visualscript</c>.</summary>
        public string Format { get; set; } = "blitz.visualscript";
        /// <summary>Format version.</summary>
        public int Version { get; set; } = 1;
        /// <summary>Display name of the script.</summary>
        public string Name { get; set; } = "Script";
        /// <summary>Optional class name for the compiled (source-generated) version. Default: the file name in PascalCase + "Graph".</summary>
        public string? ClassName { get; set; }
        /// <summary>Optional namespace for the compiled version. Default: <c>$(RootNamespace).VisualScripts</c>.</summary>
        public string? Namespace { get; set; }
        /// <summary>Seed of the script's deterministic random generator (random nodes).</summary>
        public int Seed { get; set; } = 1;
        /// <summary>Graph-level variables, shared by the event graph and every function.</summary>
        public List<VsVariableDef> Variables { get; set; } = new List<VsVariableDef>();
        /// <summary>The event graph: event entry nodes and everything they run.</summary>
        public VsGraphDef Graph { get; set; } = new VsGraphDef();
        /// <summary>Functions (sub-graphs with inputs and outputs) callable from the event graph and from each other.</summary>
        public List<VsFunctionDef> Functions { get; set; } = new List<VsFunctionDef>();

        /// <summary>Finds a variable by name, or null.</summary>
        public VsVariableDef? FindVariable(string? name)
        {
            if (name == null) return null;
            foreach (var v in Variables) if (v.Name == name) return v;
            return null;
        }

        /// <summary>Finds a function by name, or null.</summary>
        public VsFunctionDef? FindFunction(string? name)
        {
            if (name == null) return null;
            foreach (var f in Functions) if (f.Name == name) return f;
            return null;
        }

        /// <summary>Index of a function, or -1.</summary>
        public int IndexOfFunction(string? name)
        {
            for (int i = 0; i < Functions.Count; i++) if (Functions[i].Name == name) return i;
            return -1;
        }

        /// <summary>Index of a variable, or -1.</summary>
        public int IndexOfVariable(string? name)
        {
            for (int i = 0; i < Variables.Count; i++) if (Variables[i].Name == name) return i;
            return -1;
        }
    }

    /// <summary>A typed graph variable.</summary>
    public sealed class VsVariableDef
    {
        /// <summary>Variable name (unique in the document).</summary>
        public string Name { get; set; } = "";
        /// <summary>Type name: bool, int, float, string, vector2, color, node, entity, any, or list&lt;T&gt;.</summary>
        public string Type { get; set; } = "float";
        /// <summary>Initial value as an invariant literal (see <see cref="VsLiteral"/>). Node variables hold a path relative to the script's self node.</summary>
        public string? Value { get; set; }
        /// <summary>Optional tooltip.</summary>
        public string? Description { get; set; }
    }

    /// <summary>A named input or output of a function.</summary>
    public sealed class VsParamDef
    {
        /// <summary>Parameter name; also the pin name on call nodes.</summary>
        public string Name { get; set; } = "";
        /// <summary>Type name.</summary>
        public string Type { get; set; } = "float";
    }

    /// <summary>A function: a sub-graph with one <c>function.entry</c> node and any number of <c>function.return</c> nodes.</summary>
    public sealed class VsFunctionDef
    {
        /// <summary>Function name (unique in the document).</summary>
        public string Name { get; set; } = "";
        /// <summary>Optional description.</summary>
        public string? Description { get; set; }
        /// <summary>Inputs, available as outputs of the entry node.</summary>
        public List<VsParamDef> Inputs { get; set; } = new List<VsParamDef>();
        /// <summary>Outputs, set by return nodes.</summary>
        public List<VsParamDef> Outputs { get; set; } = new List<VsParamDef>();
        /// <summary>The function body.</summary>
        public VsGraphDef Graph { get; set; } = new VsGraphDef();
    }

    /// <summary>Nodes, links, comments and groups of one graph.</summary>
    public sealed class VsGraphDef
    {
        /// <summary>Nodes in file order. Instruction order (and so event order within a frame) follows this order.</summary>
        public List<VsNodeDef> Nodes { get; set; } = new List<VsNodeDef>();
        /// <summary>Exec and data links.</summary>
        public List<VsLinkDef> Links { get; set; } = new List<VsLinkDef>();
        /// <summary>Free-floating comment boxes.</summary>
        public List<VsCommentDef> Comments { get; set; } = new List<VsCommentDef>();
        /// <summary>Named node groups (drawn as frames around their nodes).</summary>
        public List<VsGroupDef> Groups { get; set; } = new List<VsGroupDef>();

        /// <summary>Finds a node by id, or null.</summary>
        public VsNodeDef? FindNode(string? id)
        {
            if (id == null) return null;
            foreach (var n in Nodes) if (n.Id == id) return n;
            return null;
        }
    }

    /// <summary>One node instance.</summary>
    public sealed class VsNodeDef
    {
        /// <summary>Node id, unique within its graph. Diagnostics and the debugger refer to nodes by id.</summary>
        public string Id { get; set; } = "";
        /// <summary>Node type id, for example <c>flow.branch</c>.</summary>
        public string Type { get; set; } = "";
        /// <summary>Canvas position (left).</summary>
        public float X { get; set; }
        /// <summary>Canvas position (top).</summary>
        public float Y { get; set; }
        /// <summary>Type-specific settings (operator, variable name, case list...). Values are invariant strings.</summary>
        public Dictionary<string, string>? Props { get; set; }
        /// <summary>Literal values of unconnected data input pins, by pin name.</summary>
        public Dictionary<string, string>? Inputs { get; set; }

        /// <summary>Reads a property, or <paramref name="fallback"/>.</summary>
        public string? Prop(string key, string? fallback = null)
        {
            string? v;
            return Props != null && Props.TryGetValue(key, out v) ? v : fallback;
        }

        /// <summary>Reads an input literal, or null.</summary>
        public string? InputLiteral(string pin)
        {
            string? v;
            return Inputs != null && Inputs.TryGetValue(pin, out v) ? v : null;
        }
    }

    /// <summary>A link from an output pin to an input pin. Exec links run flow; data links carry values.</summary>
    public sealed class VsLinkDef
    {
        /// <summary>Source node id.</summary>
        public string From { get; set; } = "";
        /// <summary>Source (output) pin name.</summary>
        public string FromPin { get; set; } = "";
        /// <summary>Target node id.</summary>
        public string To { get; set; } = "";
        /// <summary>Target (input) pin name.</summary>
        public string ToPin { get; set; } = "";
    }

    /// <summary>A comment box on the canvas.</summary>
    public sealed class VsCommentDef
    {
        /// <summary>Comment id.</summary>
        public string Id { get; set; } = "";
        /// <summary>Text.</summary>
        public string Text { get; set; } = "";
        /// <summary>Left.</summary>
        public float X { get; set; }
        /// <summary>Top.</summary>
        public float Y { get; set; }
        /// <summary>Width.</summary>
        public float W { get; set; } = 220;
        /// <summary>Height.</summary>
        public float H { get; set; } = 80;
        /// <summary>Tint as #RRGGBB or #RRGGBBAA.</summary>
        public string? Color { get; set; }
    }

    /// <summary>A titled group of nodes; the editor draws a frame around them and moves them together.</summary>
    public sealed class VsGroupDef
    {
        /// <summary>Group id.</summary>
        public string Id { get; set; } = "";
        /// <summary>Title shown on the frame.</summary>
        public string Title { get; set; } = "";
        /// <summary>Ids of member nodes.</summary>
        public List<string> Nodes { get; set; } = new List<string>();
        /// <summary>Tint as #RRGGBB or #RRGGBBAA.</summary>
        public string? Color { get; set; }
    }
}
