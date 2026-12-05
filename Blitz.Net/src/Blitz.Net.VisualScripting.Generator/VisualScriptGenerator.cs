using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Blitz.Net.VisualScripting.Generator
{
    /// <summary>
    /// Compiles every <c>*.bvs.json</c> AdditionalFile into a CompiledVisualScript subclass (one class per file).
    /// Graphs that use node types the generator does not know (custom nodes registered at run time) are skipped
    /// with warning BVSG002 and can still be interpreted.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class VisualScriptGenerator : IIncrementalGenerator
    {
        private static readonly DiagnosticDescriptor GraphError = new DiagnosticDescriptor(
            "BVSG001", "Visual script error", "{0}: {1}", "Blitz.VisualScripting", DiagnosticSeverity.Error, true);
        private static readonly DiagnosticDescriptor Skipped = new DiagnosticDescriptor(
            "BVSG002", "Visual script not compiled", "{0}: not compiled to C# ({1}); it can still be interpreted with VisualScriptNode", "Blitz.VisualScripting", DiagnosticSeverity.Warning, true);
        private static readonly DiagnosticDescriptor BadJson = new DiagnosticDescriptor(
            "BVSG003", "Invalid visual script file", "{0}: {1}", "Blitz.VisualScripting", DiagnosticSeverity.Error, true);
        private static readonly DiagnosticDescriptor GraphWarning = new DiagnosticDescriptor(
            "BVSG004", "Visual script warning", "{0}: {1}", "Blitz.VisualScripting", DiagnosticSeverity.Warning, true);

        /// <inheritdoc/>
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var files = context.AdditionalTextsProvider
                .Where(static f => f.Path.EndsWith(".bvs.json", StringComparison.OrdinalIgnoreCase))
                .Select(static (f, ct) => (Path: f.Path, Text: f.GetText(ct)?.ToString() ?? ""));
            var ns = context.AnalyzerConfigOptionsProvider.Select(static (o, _) =>
            {
                string? v;
                if (o.GlobalOptions.TryGetValue("build_property.BlitzVisualScriptNamespace", out v) && !string.IsNullOrWhiteSpace(v)) return v!;
                if (o.GlobalOptions.TryGetValue("build_property.RootNamespace", out v) && !string.IsNullOrWhiteSpace(v)) return v + ".VisualScripts";
                return "VisualScripts";
            });
            context.RegisterSourceOutput(files.Combine(ns), static (spc, pair) => Generate(spc, pair.Left.Path, pair.Left.Text, pair.Right));
        }

        private static void Generate(SourceProductionContext spc, string path, string text, string defaultNs)
        {
            string file = Path.GetFileName(path);
            var loc = Location.Create(path, new TextSpan(0, 0), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0)));
            VsDocument doc;
            try { doc = MiniJson.ToDocument(MiniJson.Parse(text)); }
            catch (Exception ex)
            {
                spc.ReportDiagnostic(Diagnostic.Create(BadJson, loc, file, ex.Message));
                return;
            }
            var c = GraphCompiler.Compile(doc, BuiltinSignatureProvider.Instance);
            bool unknown = false, errors = false;
            foreach (var d in c.Diagnostics)
            {
                if (d.Code == "BVS001") { unknown = true; continue; }
                if (d.Severity == VsSeverity.Error) { errors = true; spc.ReportDiagnostic(Diagnostic.Create(GraphError, loc, file, d.ToString())); }
                else if (d.Severity == VsSeverity.Warning) spc.ReportDiagnostic(Diagnostic.Create(GraphWarning, loc, file, d.ToString()));
            }
            if (unknown)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Skipped, loc, file, "it uses node types the generator does not know"));
                return;
            }
            if (errors) return;

            string className = !string.IsNullOrWhiteSpace(doc.ClassName) ? doc.ClassName! : ClassFromFile(file);
            string ns = !string.IsNullOrWhiteSpace(doc.Namespace) ? doc.Namespace! : defaultNs;
            string source;
            try { source = new CSharpEmitter(c).Emit(ns, className); }
            catch (NotSupportedException ex)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Skipped, loc, file, ex.Message));
                return;
            }
            spc.AddSource(className + ".bvs.g.cs", SourceText.From(source, Encoding.UTF8));
        }

        internal static string ClassFromFile(string file)
        {
            string stem = file.EndsWith(".bvs.json", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 9) : file;
            var sb = new StringBuilder();
            bool up = true;
            foreach (char ch in stem)
            {
                if (char.IsLetterOrDigit(ch)) { sb.Append(up ? char.ToUpperInvariant(ch) : ch); up = false; }
                else up = true;
            }
            if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, 'G');
            return sb.Append("Graph").ToString();
        }
    }
}
