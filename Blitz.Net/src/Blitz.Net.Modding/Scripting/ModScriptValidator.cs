using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding;

/// <summary>
/// Static checks a mod script must pass before it runs: the graph compiles, every node type is one the mod's
/// granted permissions expose, and (unless <see cref="ModPermissions.SceneQuery"/> is granted) node literals cannot
/// name nodes outside the mod's own subtree. Together with the run-time budgets of <see cref="ModSandbox"/> this is
/// the capability sandbox: a mod can only touch what it is handed.
/// </summary>
public static class ModScriptValidator
{
    /// <summary>Validates <paramref name="doc"/>; returns false and appends errors when the script must not run.</summary>
    public static bool Validate(VsDocument doc, string modId, string scriptPath, IReadOnlySet<string> granted, ModSandboxPolicy policy, List<ModDiagnostic> diagnostics)
    {
        int before = diagnostics.Count;
        var compilation = VsRuntime.Compile(doc);
        if (compilation.HasErrors)
        {
            // Unknown node types are usually missing permissions or a game API that is not registered: say so.
            foreach (var d in compilation.Diagnostics.Where(d => d.Severity == VsSeverity.Error))
                diagnostics.Add(ModDiagnostic.Error(ModCodes.ScriptError, modId, $"{scriptPath}: {d.Message}{(d.NodeId != null ? " (node '" + d.NodeId + "')" : "")}"));
            return false;
        }

        void CheckNodes(IEnumerable<VsNodeDef> nodes, string? function)
        {
            foreach (var n in nodes)
            {
                string where = $"{scriptPath}: node '{n.Id}' ({n.Type}){(function != null ? " in function " + function : "")}";
                var required = ModPermissions.RequiredFor(n.Type);
                if (required == null)
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.PermissionDenied, modId, $"{where} is not available to mods."));
                else if (required.Length > 0 && !granted.Contains(required))
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.PermissionDenied, modId, $"{where} needs permission '{required}', which the mod was not granted (add it to \"permissions\" in mod.json)."));
            }
        }
        CheckNodes(doc.Graph.Nodes, null);
        foreach (var f in doc.Functions) CheckNodes(f.Graph.Nodes, f.Name);

        if (!policy.AllowEscapingNodePaths && !granted.Contains(ModPermissions.SceneQuery))
        {
            foreach (var ir in compilation.Functions.Prepend(compilation.Main))
            {
                foreach (var slot in ir.Slots)
                {
                    if (!slot.IsConst || slot.Type.Kind != VsKind.Node || slot.Type.IsList || IsContained(slot.Literal)) continue;
                    var owner = ir.Instrs.Concat(ir.Pures).FirstOrDefault(o => o.In.Contains(slot.Index));
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.PermissionDenied, modId,
                        $"{scriptPath}: node path '{slot.Literal}'{(owner != null ? " on node '" + owner.NodeId + "'" : "")} leaves the mod's own subtree; that needs permission '{ModPermissions.SceneQuery}'."));
                }
            }
            for (int i = 0; i < doc.Variables.Count && i < compilation.VariableTypes.Count; i++)
            {
                var t = compilation.VariableTypes[i];
                if (t.Kind == VsKind.Node && !IsContained(doc.Variables[i].Value))
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.PermissionDenied, modId,
                        $"{scriptPath}: variable '{doc.Variables[i].Name}' names node '{doc.Variables[i].Value}' outside the mod's own subtree; that needs permission '{ModPermissions.SceneQuery}'."));
            }
        }
        return !diagnostics.Skip(before).Any(d => d.IsError);
    }

    /// <summary>True for node literals that stay inside the mod: empty, <c>$self</c>, <c>$parent</c> (the mod root) or a path below the script.</summary>
    public static bool IsContained(string? literal)
    {
        if (string.IsNullOrEmpty(literal) || literal == VsLiteral.Self || literal == VsLiteral.Parent || literal == ".") return true;
        if (literal.StartsWith('/') || literal.StartsWith('$')) return false;
        foreach (var seg in literal.Split('/')) if (seg == "..") return false;
        return true;
    }
}
