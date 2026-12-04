using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace Blitz.Net.Blazor;

/// <summary>High-throughput imports: pixel and audio buffers cross to JavaScript as memory views, without serialization.</summary>
[SupportedOSPlatform("browser")]
internal static partial class BlitzInterop
{
    public const string Module = "blitz";
    private static Task? _import;

    public static Task EnsureImportedAsync() =>
        _import ??= JSHost.ImportAsync(Module, "../_content/Blitz.Net.Blazor/blitz.js");

    [JSImport("blit", Module)]
    public static partial void Blit(string id, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels, int width, int height);

    [JSImport("writeAudio", Module)]
    private static partial void WriteAudioBytes(string id, [JSMarshalAs<JSType.MemoryView>] Span<byte> samples);

    /// <summary>Float spans are not marshallable as memory views, so the samples travel as raw bytes and JS views them as Float32Array.</summary>
    public static void WriteAudio(string id, Span<float> samples) => WriteAudioBytes(id, MemoryMarshal.AsBytes(samples));

    public static void Present(string id, Graphics.Texture2D fb) =>
        Blit(id, MemoryMarshal.AsBytes(fb.Pixels.AsSpan()), fb.Width, fb.Height);
}
