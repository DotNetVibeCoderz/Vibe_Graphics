using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Native.Interop;

namespace Blitz.Net.Native;

/// <summary>
/// Entry point for the Rust native library (<c>blitz_native</c>): availability and version checks, and the
/// library resolver. Native features are optional — always check <see cref="IsAvailable"/> (or use the
/// <c>CreateOrManaged</c> helpers) so the game falls back to the managed implementations where the native
/// library is missing (e.g. WebAssembly, or a platform you did not build for).
/// </summary>
public static class BlitzNative
{
    /// <summary>The API major version these bindings were written for. A library with another major is refused.</summary>
    public const int ExpectedMajorVersion = 1;

    private static readonly Lazy<(bool Ok, uint Version, string? Error)> s_probe = new(Probe);

    /// <summary>True when the native library was found, loaded, and has a compatible API version.</summary>
    public static bool IsAvailable => s_probe.Value.Ok;

    /// <summary>Packed native API version (<c>major &lt;&lt; 16 | minor</c>), 0 if unavailable.</summary>
    public static uint Version => s_probe.Value.Version;

    /// <summary>Version as "major.minor", or null if unavailable.</summary>
    public static string? VersionString => s_probe.Value.Version == 0 ? null : $"{s_probe.Value.Version >> 16}.{s_probe.Value.Version & 0xFFFF}";

    /// <summary>Why the library is unavailable (null when available).</summary>
    public static string? UnavailableReason => s_probe.Value.Error;

    /// <summary>Throws a descriptive exception when the native library cannot be used.</summary>
    public static void EnsureAvailable()
    {
        if (!IsAvailable) throw new DllNotFoundException($"Blitz.Net native library unavailable: {UnavailableReason}");
    }

    private static (bool, uint, string?) Probe()
    {
        try
        {
            uint v = NativeMethods.blitz_native_version();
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
        OperatingSystem.IsWindows() ? "blitz_native.dll" :
        OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() ? "libblitz_native.dylib" :
        "libblitz_native.so";

    /// <summary>Portable runtime identifier of the current process (win-x64, linux-arm64, osx-arm64...).</summary>
    public static string PortableRid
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

#pragma warning disable CA2255 // The resolver must be installed before the first P/Invoke of this assembly; a library module initializer is the only reliable hook.
    [ModuleInitializer]
    internal static void InstallResolver()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(BlitzNative).Assembly, Resolve); }
        catch (InvalidOperationException) { /* a resolver was already set by the host */ }
    }
#pragma warning restore CA2255

    /// <summary>
    /// Probes, in order: the default search (next to the app, deps.json runtimes), then
    /// <c>runtimes/&lt;rid&gt;/native/</c> under the app base and under this assembly's folder, then the
    /// assembly folder itself. Statically linked builds (iOS) resolve through "__Internal".
    /// </summary>
    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != NativeMethods.Library) return IntPtr.Zero;
        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var h)) return h;
        if (OperatingSystem.IsIOS() && NativeLibrary.TryLoad("__Internal", out h)) return h;

        string file = LibraryFileName, rid = PortableRid;
        var roots = new List<string>(2) { AppContext.BaseDirectory };
#pragma warning disable IL3000 // Location is empty in single-file apps; that case is handled (falls back to AppContext.BaseDirectory).
        string? asmDir = Path.GetDirectoryName(typeof(BlitzNative).Assembly.Location);
#pragma warning restore IL3000
        if (!string.IsNullOrEmpty(asmDir) && !roots.Contains(asmDir)) roots.Add(asmDir);
        foreach (var root in roots)
        {
            foreach (var candidate in new[] { Path.Combine(root, "runtimes", rid, "native", file), Path.Combine(root, file) })
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out h)) return h;
        }
        return IntPtr.Zero;
    }
}
