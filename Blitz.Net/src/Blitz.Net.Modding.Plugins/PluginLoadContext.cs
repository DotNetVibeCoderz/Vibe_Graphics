using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Blitz.Net.Modding.Plugins;

/// <summary>
/// A collectible <see cref="AssemblyLoadContext"/> for one mod's plugin assemblies.
/// <para>
/// Shared assemblies (the engine, the BCL, UI frameworks, and anything the game already loaded) resolve from the
/// default context, so plugin types implement the very same <see cref="IGamePlugin"/> the game sees. Everything else is
/// read from the mod's files and loaded from memory (no file locks, so hot reload can rewrite the DLL).
/// </para>
/// <para>
/// Collectible contexts unload once nothing references their types: <see cref="AssemblyLoadContext.Unload"/> only starts
/// that; the GC finishes it.
/// </para>
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly Func<string, byte[]?> _readFile;
    private readonly IReadOnlyCollection<string> _sharedPrefixes;

    /// <summary>Assembly-name prefixes always taken from the default context.</summary>
    public static IReadOnlyList<string> DefaultSharedPrefixes { get; } =
        ["Blitz.Net", "System", "Microsoft", "netstandard", "mscorlib", "Avalonia", "SkiaSharp", "HarfBuzzSharp"];

    /// <summary>
    /// Creates a context. <paramref name="readFile"/> returns the bytes of a file name (for example "Newtonsoft.Json.dll")
    /// next to the plugin, or null.
    /// </summary>
    public PluginLoadContext(string name, Func<string, byte[]?> readFile, IEnumerable<string>? extraSharedPrefixes = null)
        : base(name, isCollectible: true)
    {
        _readFile = readFile;
        _sharedPrefixes = [.. DefaultSharedPrefixes, .. extraSharedPrefixes ?? []];
    }

    /// <summary>Assemblies loaded into this context.</summary>
    public List<string> LoadedNames { get; } = [];

    /// <summary>True when <paramref name="name"/> resolves from the default context.</summary>
    public bool IsShared(AssemblyName name)
    {
        var simple = name.Name ?? "";
        foreach (var p in _sharedPrefixes)
            if (simple.Equals(p, StringComparison.OrdinalIgnoreCase) || simple.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var a in Default.Assemblies)
            if (string.Equals(a.GetName().Name, simple, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <inheritdoc/>
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (IsShared(assemblyName)) return null;   // null = fall back to the default context
        var bytes = _readFile(assemblyName.Name + ".dll");
        if (bytes == null) return null;
        return LoadBytes(bytes, assemblyName.Name!);
    }

    /// <summary>Loads an assembly image (and its symbols when given) into this context.</summary>
    public Assembly LoadBytes(byte[] image, string name, byte[]? pdb = null)
    {
        LoadedNames.Add(name);
        using var s = new MemoryStream(image, writable: false);
        if (pdb == null) return LoadFromStream(s);
        using var p = new MemoryStream(pdb, writable: false);
        return LoadFromStream(s, p);
    }

    /// <inheritdoc/>
    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) => IntPtr.Zero; // native libraries are not supported in plugins
}

/// <summary>
/// One plugin assembly loaded in its own <see cref="PluginLoadContext"/>, with the instances created from it. Dispose
/// (or <see cref="Unload"/>) to release it; <see cref="IsCollected"/> tells when the runtime actually freed it.
/// </summary>
/// <typeparam name="T">The plugin interface (<see cref="IGamePlugin"/>, an editor plugin interface...).</typeparam>
public sealed class LoadedPlugin<T> : IDisposable where T : class
{
    private PluginLoadContext? _context;
    private readonly WeakReference _weak;
    private List<T> _instances;

    internal LoadedPlugin(PluginLoadContext context, Assembly assembly, List<T> instances)
    {
        _context = context;
        _weak = new WeakReference(context, trackResurrection: true);
        AssemblyName = assembly.GetName().Name ?? "?";
        _instances = instances;
    }

    /// <summary>Simple name of the plugin assembly.</summary>
    public string AssemblyName { get; }
    /// <summary>The created instances (empty after unload).</summary>
    public IReadOnlyList<T> Instances => _instances;
    /// <summary>The load context, until unloaded.</summary>
    public PluginLoadContext? Context => _context;
    /// <summary>A weak reference to the context: dead once the GC has collected it.</summary>
    public WeakReference ContextReference => _weak;
    /// <summary>True once the context was collected.</summary>
    public bool IsCollected => !_weak.IsAlive;

    /// <summary>Drops the instances and starts unloading the context.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Unload()
    {
        _instances = [];
        _context?.Unload();
        _context = null;
    }

    /// <summary>
    /// Runs the GC until the context is collected or <paramref name="maxAttempts"/> collections passed. Returns true
    /// when collected. For tests and diagnostics; a game does not need to wait.
    /// </summary>
    public bool WaitForCollection(int maxAttempts = 20)
    {
        for (int i = 0; i < maxAttempts && _weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return !_weak.IsAlive;
    }

    /// <inheritdoc/>
    public void Dispose() => Unload();
}

/// <summary>Loads plugin assemblies into collectible contexts and instantiates the implementations of an interface.</summary>
public static class PluginHost
{
    /// <summary>True when assemblies can be loaded at run time (JIT, not the browser).</summary>
    public static bool IsSupported => RuntimeFeature.IsDynamicCodeSupported && !OperatingSystem.IsBrowser();

    /// <summary>
    /// Loads <paramref name="image"/> into a new <see cref="PluginLoadContext"/> and creates one <typeparamref name="T"/>
    /// per public non-abstract type implementing it (or only <paramref name="typeName"/>). Dependencies are resolved
    /// through <paramref name="readFile"/>. Throws when nothing implements <typeparamref name="T"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static LoadedPlugin<T> Load<T>(string name, byte[] image, Func<string, byte[]?> readFile, string? typeName = null, byte[]? symbols = null,
        IEnumerable<string>? extraSharedPrefixes = null) where T : class
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Assembly plugins need a JIT runtime; they do not work in Native AOT builds or the browser. Use scripted mods there.");
        var ctx = new PluginLoadContext(name, readFile, extraSharedPrefixes);
        try
        {
            var asm = ctx.LoadBytes(image, name, symbols);
            var types = typeName != null
                ? [asm.GetType(typeName, throwOnError: true)!]
                : asm.GetExportedTypes().Where(t => typeof(T).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false } && t.GetConstructor(Type.EmptyTypes) != null).ToArray();
            if (types.Length == 0)
                throw new InvalidOperationException($"'{name}' has no public type implementing {typeof(T).FullName}. If it implements an interface with that name, it was compiled against another copy of the assembly that defines it.");
            var list = new List<T>();
            foreach (var t in types)
            {
                if (Activator.CreateInstance(t) is not T inst) throw new InvalidOperationException($"'{t.FullName}' does not implement {typeof(T).FullName}.");
                list.Add(inst);
            }
            return new LoadedPlugin<T>(ctx, asm, list);
        }
        catch
        {
            ctx.Unload();
            throw;
        }
    }

    /// <summary>Loads a plugin assembly that lives inside a mod (<paramref name="path"/> relative to the mod root); dependencies are looked up next to it.</summary>
    public static LoadedPlugin<T> LoadFromMod<T>(IModContentSource source, string path, string? typeName = null, string? contextName = null) where T : class
    {
        path = ModPath.Normalize(path);
        string dir = path.Contains('/') ? path[..path.LastIndexOf('/')] + "/" : "";
        byte[]? Read(string file) => source.Exists(dir + file) ? ReadAll(source, dir + file) : null;
        var pdbPath = Path.ChangeExtension(path, ".pdb");
        var pdb = source.Exists(pdbPath) ? ReadAll(source, pdbPath) : null;
        return Load<T>(contextName ?? Path.GetFileNameWithoutExtension(path), ReadAll(source, path), Read, typeName, pdb);
    }

    internal static byte[] ReadAll(IModContentSource source, string path)
    {
        using var s = source.Open(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
