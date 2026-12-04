namespace Blitz.Net.Samples.Shared;

/// <summary>Gallery metadata for one demo, in English and Bahasa Indonesia.</summary>
public sealed record DemoInfo(
    string Id,
    string Category,
    string Title,
    string TitleId,
    string Description,
    string DescriptionId,
    string Controls,
    string ControlsId,
    string SourceFile,
    string[] Features,
    Func<Game> Create,
    /// <summary>False for demos that need native code or the network and cannot run in the browser.</summary>
    bool RunsInBrowser = true)
{
    public string GetTitle(bool indonesian) => indonesian ? TitleId : Title;
    public string GetDescription(bool indonesian) => indonesian ? DescriptionId : Description;
    public string GetControls(bool indonesian) => indonesian ? ControlsId : Controls;
}

/// <summary>Every demo shown by the Blitz.Net Game &amp; Animation Gallery (Avalonia and Blazor).</summary>
public static class DemoCatalog
{
    private static readonly List<DemoInfo> _demos = [];

    public static IReadOnlyList<DemoInfo> All => _demos;

    public static IEnumerable<string> Categories => _demos.Select(d => d.Category).Distinct();

    /// <summary>Lets add-on assemblies (physics, audio, AI samples) contribute demos.</summary>
    public static void Register(DemoInfo demo)
    {
        if (_demos.Any(d => d.Id == demo.Id)) return;
        _demos.Add(demo);
    }

    public static DemoInfo? Find(string id) => _demos.FirstOrDefault(d => d.Id == id);

    /// <summary>The C# source of a demo, embedded at build time.</summary>
    public static string GetSource(DemoInfo demo) => GetSource(demo.SourceFile);

    public static string GetSource(string file)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            using var s = asm.GetManifestResourceStream("Source." + file);
            if (s != null) return new StreamReader(s).ReadToEnd().Replace("\r\n", "\n");
        }
        return $"// Source for {file} is not embedded.";
    }

    static DemoCatalog()
    {
        Demos.CoreDemos.Register();
        Demos.ModuleDemos.Register();
    }
}
