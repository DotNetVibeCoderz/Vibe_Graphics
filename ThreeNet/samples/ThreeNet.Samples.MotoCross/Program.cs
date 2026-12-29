using System.Buffers.Binary;
using System.IO.Compression;
using Avalonia;
using MotoCross.Game;
using ThreeNet;

namespace MotoCross;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        int captureIdx = Array.IndexOf(args, "--capture");
        if (captureIdx >= 0 && captureIdx + 1 < args.Length)
        {
            return RunHeadlessCapture(args, args[captureIdx + 1]);
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int RunHeadlessCapture(string[] args, string outputPath)
    {
        GraphicsPreset preset = GraphicsPreset.High;
        TimeOfDay time = TimeOfDay.Sunset;
        CameraMode cameraMode = CameraMode.Chase;
        int width = 1280;
        int height = 720;
        int frames = 4;

        for (int i = 0; i < args.Length - 1; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--preset":
                    preset = args[i + 1].ToLowerInvariant() switch
                    {
                        "mobile" => GraphicsPreset.Mobile,
                        "balanced" => GraphicsPreset.Balanced,
                        "ultra" => GraphicsPreset.Ultra,
                        _ => GraphicsPreset.High,
                    };
                    break;
                case "--time":
                    time = args[i + 1].ToLowerInvariant() switch
                    {
                        "morning" => TimeOfDay.Morning,
                        "noon" => TimeOfDay.Noon,
                        "night" => TimeOfDay.Night,
                        _ => TimeOfDay.Sunset,
                    };
                    break;
                case "--camera":
                    cameraMode = args[i + 1].ToLowerInvariant() switch
                    {
                        "cockpit" => CameraMode.Cockpit,
                        "cinematic" => CameraMode.Cinematic,
                        "pond" => CameraMode.PondShowcase,
                        _ => CameraMode.Chase,
                    };
                    break;
                case "--width":
                    int.TryParse(args[i + 1], out width);
                    break;
                case "--height":
                    int.TryParse(args[i + 1], out height);
                    break;
                case "--frames":
                    int.TryParse(args[i + 1], out frames);
                    break;
            }
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using GameWorld world = new();
        world.Audio.Muted = true;
        world.CameraView = cameraMode;
        if (world.Time != time)
        {
            world.ApplyTimeOfDay(time);
        }

        long initMs = sw.ElapsedMilliseconds;
        sw.Restart();

        RendererOptions options = GraphicsPresets.Create(preset, world, bgraOutput: false) with
        {
            Width = Math.Max(64, width),
            Height = Math.Max(64, height),
        };

        using Renderer renderer = Renderer.CreateOffscreen(options);
        int steps = Math.Max(1, frames);
        for (int f = 0; f < steps; f++)
        {
            world.Update(1f / 60f, default, f / 60.0);
            renderer.Render(world.Scene, world.CameraNode);
        }

        byte[] rgba = renderer.ReadPixels();
        FrameStats stats = renderer.Stats;
        long renderMs = sw.ElapsedMilliseconds;

        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        WritePngRgba(outputPath, options.Width, options.Height, rgba);
        Console.WriteLine(
            $"Captured {outputPath} ({options.Width}x{options.Height}, preset={preset}, time={time}, cam={cameraMode}) " +
            $"init={initMs}ms render({steps}f)={renderMs}ms draws={stats.DrawCalls} tris={stats.Triangles} " +
            $"visible={stats.VisibleNodes} culled={stats.CulledNodes} shadows={stats.ShadowLayers} " +
            $"procInstances={world.ProceduralInstanceCount}({world.ProceduralChunkCount} chunks) adapter={renderer.AdapterName}");
        return 0;
    }

    private static void WritePngRgba(string path, int width, int height, ReadOnlySpan<byte> rgba)
    {
        using FileStream fs = File.Create(path);
        fs.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(fs, "IHDR"u8, ihdr);

        using MemoryStream idatStream = new();
        using (ZLibStream zlib = new(idatStream, CompressionLevel.Fastest, leaveOpen: true))
        {
            int stride = width * 4;
            byte[] row = new byte[stride + 1];
            row[0] = 0; // filter: None
            for (int y = 0; y < height; y++)
            {
                rgba.Slice(y * stride, stride).CopyTo(row.AsSpan(1));
                zlib.Write(row, 0, row.Length);
            }
        }

        WriteChunk(fs, "IDAT"u8, idatStream.ToArray());
        WriteChunk(fs, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        stream.Write(data);

        uint crc = Crc32(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        UpdateCrc(ref crc, type);
        UpdateCrc(ref crc, data);
        return ~crc;

        static void UpdateCrc(ref uint c, ReadOnlySpan<byte> bytes)
        {
            foreach (byte b in bytes)
            {
                c ^= b;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB8_8320u : c >> 1;
                }
            }
        }
    }
}
