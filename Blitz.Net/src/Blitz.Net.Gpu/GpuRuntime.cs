using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;

namespace Blitz.Net.Gpu;

/// <summary>
/// Availability of the native GPU library (<c>blitz_gpu</c>). The GPU backend is optional: check
/// <see cref="IsAvailable"/>, or simply use <see cref="GpuRenderBackend.CreateOrNull"/>, which returns null when
/// the library or a GPU adapter is missing (WebAssembly, a platform you did not build for, a GPU-less server).
/// </summary>
public static class GpuRuntime
{
    /// <summary>The API major version these bindings were written for.</summary>
    public const int ExpectedMajorVersion = 1;

    private static readonly Lazy<(bool Ok, uint Version, string? Error)> s_probe = new(Probe);

    /// <summary>True when the native library was found, loaded, and has a compatible API version.</summary>
    public static bool IsAvailable => s_probe.Value.Ok;

    /// <summary>Packed native API version (<c>major &lt;&lt; 16 | minor</c>), 0 if unavailable.</summary>
    public static uint Version => s_probe.Value.Version;

    /// <summary>Why the library is unavailable (null when available).</summary>
    public static string? UnavailableReason => s_probe.Value.Error;

    private static (bool, uint, string?) Probe()
    {
        if (OperatingSystem.IsBrowser()) return (false, 0, "the GPU backend is not available in the browser");
        try
        {
            uint v = GpuNative.bg_version();
            if (v >> 16 != ExpectedMajorVersion)
                return (false, v, $"API version {v >> 16}.{v & 0xFFFF} is not compatible with {ExpectedMajorVersion}.x");
            return (true, v, null);
        }
        catch (DllNotFoundException e) { return (false, 0, e.Message); }
        catch (EntryPointNotFoundException e) { return (false, 0, e.Message); }
        catch (BadImageFormatException e) { return (false, 0, e.Message); }
    }

    /// <summary>File name of the native library on the current OS.</summary>
    public static string LibraryFileName =>
        OperatingSystem.IsWindows() ? "blitz_gpu.dll" :
        OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() ? "libblitz_gpu.dylib" :
        "libblitz_gpu.so";

    private static string PortableRid
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsAndroid() ? "android" :
                        OperatingSystem.IsIOS() ? "ios" : "linux";
            string arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.X86 => "x86",
                Architecture.Arm64 => "arm64",
                Architecture.Arm => "arm",
                var a => a.ToString().ToLowerInvariant(),
            };
            return $"{os}-{arch}";
        }
    }

#pragma warning disable CA2255 // The resolver must be installed before the first P/Invoke of this assembly.
    [ModuleInitializer]
    internal static void InstallResolver()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(GpuRuntime).Assembly, Resolve); }
        catch (InvalidOperationException) { /* a resolver was already set by the host */ }
    }
#pragma warning restore CA2255

    /// <summary>Probes the default search, then <c>runtimes/&lt;rid&gt;/native/</c> and the assembly folder.</summary>
    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != GpuNative.Library) return IntPtr.Zero;
        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var h)) return h;
        string file = LibraryFileName, rid = PortableRid;
        var roots = new List<string>(2) { AppContext.BaseDirectory };
#pragma warning disable IL3000 // Location is empty in single-file apps; AppContext.BaseDirectory covers that case.
        string? asmDir = Path.GetDirectoryName(typeof(GpuRuntime).Assembly.Location);
#pragma warning restore IL3000
        if (!string.IsNullOrEmpty(asmDir) && !roots.Contains(asmDir)) roots.Add(asmDir);
        foreach (var root in roots)
        foreach (var candidate in new[] { Path.Combine(root, "runtimes", rid, "native", file), Path.Combine(root, file) })
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out h)) return h;
        return IntPtr.Zero;
    }
}
