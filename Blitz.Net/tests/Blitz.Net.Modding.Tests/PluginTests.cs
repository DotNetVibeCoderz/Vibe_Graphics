using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Blitz.Net.Modding;
using Blitz.Net.Modding.Plugins;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Blitz.Net.Modding.Tests;

/// <summary>Plugins compiled by these tests report here (the test assembly is shared with plugin contexts).</summary>
public static class PluginProbe
{
    public static readonly ConcurrentQueue<string> Events = new();
}

/// <summary>A stand-in for the editor's IEditorPlugin, to test the generic editor extension loader.</summary>
public interface ITestEditorExtension
{
    string Name { get; }
}

[Collection("plugins")]
public class PluginTests
{
    private const string PluginSource = """
        using Blitz.Net.Modding.Plugins;
        using Blitz.Net.VisualScripting;
        namespace TestMod;
        public sealed class HelloPlugin : IGamePlugin
        {
            private IPluginContext? _ctx;
            public void OnLoad(IPluginContext context)
            {
                _ctx = context;
                Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("load:" + context.Mod.Id);
                context.RegisterModApiNode(new VsNodeDefinition(
                    new VsNodeInfo("game.plugin_hello", "Hello", "Game", "from a plugin", VsNodeKind.Impure),
                    s => s.ExecIn().ExecOut(),
                    static (ref VsContext c) => { Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("node"); return 0; }));
                context.OnUnload(() => Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("cleanup"));
            }
            public void OnEnable() => Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("enable");
            public void OnDisable() => Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("disable");
            public void OnUnload() { Blitz.Net.Modding.Tests.PluginProbe.Events.Enqueue("unload"); _ctx = null; }
        }
        public sealed class EditorThing : Blitz.Net.Modding.Tests.ITestEditorExtension
        {
            public string Name => "Editor thing";
        }
        """;

    internal static byte[] Compile(string assemblyName, string source)
    {
        var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var refs = tpa.Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(p => MetadataReference.CreateFromFile(p)).ToList();
        var compilation = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return ms.ToArray();
    }

    private static readonly Lazy<byte[]> PluginImage = new(() => Compile("TestMod.Plugin", PluginSource));

    internal static MemoryModSource PluginMod(string id = "plugin-mod")
    {
        var src = TestUtil.Mod(id, extra: """ "entryPoints": { "plugin": "plugins/TestMod.Plugin.dll", "editorPlugin": "plugins/TestMod.Plugin.dll" } """);
        src.Add("plugins/TestMod.Plugin.dll", PluginImage.Value);
        return src;
    }

    private static string[] Drain() { var l = new List<string>(); while (PluginProbe.Events.TryDequeue(out var e)) l.Add(e); return l.ToArray(); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadRunAndUnload(MemoryModSource src)
    {
        var tree = new SceneTree();
        var m = new ModManager().UseAssemblyPlugins();
        m.AddSource(src).Attach(tree, null);
        m.Discover();
        m.Apply();
        var mod = m.Get("plugin-mod")!;
        Assert.Equal(ModState.Active, mod.State);
        Assert.True(VsNodeRegistry.IsRegistered("game.plugin_hello"));
        var handle = Assert.IsType<AssemblyPluginHandle>(mod.Plugin);
        Assert.True(handle.Plugin.Context!.IsCollectible);
        var weak = handle.Plugin.ContextReference;

        // a plain mod script calls the node the plugin exposed
        var b = new VsBuilder("UsesPlugin");
        var r = b.Node("event.ready", 0, 0);
        b.Exec(r, b.Node("game.plugin_hello", 200, 0));
        var scripted = SandboxTests.ScriptMod("uses-plugin", [], b.Document);
        // (run it in a separate manager so it does not keep the plugin alive)
        var m2 = new ModManager();
        m2.AddSource(scripted).Attach(tree, null);
        m2.Discover(); m2.Apply();
        SandboxTests.Step(tree, m2, 1);
        m2.Dispose();
        SandboxTests.Step(tree, m2, 1);

        m.Dispose();   // OnDisable, OnUnload, cleanups, ALC.Unload
        Assert.Null(mod.Plugin);
        Assert.False(VsNodeRegistry.IsRegistered("game.plugin_hello"));
        return weak;
    }

    [Fact]
    public void Plugin_Lifecycle_And_Unload_Collects_The_Context()
    {
        Drain();
        var weak = LoadRunAndUnload(PluginMod());
        Assert.Equal(["load:plugin-mod", "enable", "node", "disable", "unload", "cleanup"], Drain());
        for (int i = 0; i < 30 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive, "the plugin's AssemblyLoadContext was not collected");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static LoadedPlugin<ITestEditorExtension>[] LoadEditor(string folder, List<string> names, List<ModDiagnostic> diags) =>
        EditorExtensionLoader.LoadFromFolder<ITestEditorExtension>(folder, e => names.Add(e.Name), diags).ToArray();

    [Fact]
    public void Editor_Extensions_Load_From_Mod_Folders_And_Unload()
    {
        var root = TestUtil.TempDir("editor-mods");
        TestUtil.WriteFolder(Path.Combine(root, "plugin-mod"), PluginMod());
        var names = new List<string>();
        var diags = new List<ModDiagnostic>();
        var loaded = LoadEditor(root, names, diags);
        Assert.Empty(diags);
        Assert.Equal(["Editor thing"], names);
        var weak = loaded[0].ContextReference;
        foreach (var l in loaded) l.Unload();
        loaded = [];
        Assert.True(WaitDead(weak));
    }

    private static bool WaitDead(WeakReference w)
    {
        for (int i = 0; i < 30 && w.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        return !w.IsAlive;
    }

    [Fact]
    public void Plugin_Mods_Fail_Cleanly_Without_A_Loader()
    {
        var m = new ModManager();   // no UseAssemblyPlugins: like a Native AOT or browser build
        m.AddSource(PluginMod());
        m.Discover(); m.Apply();
        var mod = m.Get("plugin-mod")!;
        Assert.Equal(ModState.Failed, mod.State);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.PluginUnsupported);
    }

    [Fact]
    public void Broken_Plugin_Is_Reported()
    {
        var src = TestUtil.Mod("broken-plugin", extra: """ "entryPoints": { "plugin": "plugins/Broken.dll" } """);
        src.Add("plugins/Broken.dll", Compile("Broken.Plugin", """
            public sealed class Bad : Blitz.Net.Modding.Plugins.IGamePlugin
            {
                public void OnLoad(Blitz.Net.Modding.Plugins.IPluginContext c) => throw new System.InvalidOperationException("nope");
                public void OnEnable() { } public void OnDisable() { } public void OnUnload() { }
            }
            """));
        src.Add("plugins/Empty.dll", Compile("Empty.Plugin", "public sealed class NotAPlugin { }"));
        var m = new ModManager().UseAssemblyPlugins();
        m.AddSource(src);
        m.AddSource(TestUtil.Mod("empty-plugin", extra: """ "entryPoints": { "plugin": "plugins/Empty.dll" } """).Add("plugins/Empty.dll", src.Read("plugins/Empty.dll")));
        m.AddSource(TestUtil.Mod("needs-broken", extra: """ "dependencies": { "broken-plugin": "*" } """));
        m.Discover(); m.Apply();
        Assert.Contains(m.Get("broken-plugin")!.Diagnostics, d => d.Code == ModCodes.PluginFailed && d.Message.Contains("nope"));
        Assert.Contains(m.Get("empty-plugin")!.Diagnostics, d => d.Code == ModCodes.PluginFailed && d.Message.Contains("IGamePlugin"));
        Assert.Equal(ModState.Failed, m.Get("needs-broken")!.State);
    }
}
