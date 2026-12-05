using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace Blitz.Net.Importers.Tiled;

/// <summary>Decodes Tiled tile-layer data: CSV, or base64 with optional zlib/gzip compression.</summary>
public static class TiledData
{
    /// <summary>
    /// Decodes a layer's data text into raw gids. <paramref name="encoding"/> is <c>csv</c>, <c>base64</c> or null
    /// (XML <c>&lt;tile&gt;</c> elements are handled by the TMX reader). zstd compression is not supported.
    /// </summary>
    public static uint[] Decode(string text, string? encoding, string? compression, int expectedCount)
    {
        if (encoding == "csv") return ParseCsv(text, expectedCount);
        if (encoding != "base64") throw new NotSupportedException($"Tiled layer encoding '{encoding}' is not supported.");
        byte[] raw = Convert.FromBase64String(text.Trim());
        raw = compression switch
        {
            null or "" => raw,
            "zlib" => Inflate(new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress)),
            "gzip" => Inflate(new GZipStream(new MemoryStream(raw), CompressionMode.Decompress)),
            "zstd" => throw new NotSupportedException("zstd-compressed Tiled layers are not supported; re-save the map with zlib, gzip or CSV."),
            _ => throw new NotSupportedException($"Tiled compression '{compression}' is not supported."),
        };
        int n = raw.Length / 4;
        var gids = new uint[expectedCount > 0 ? expectedCount : n];
        for (int i = 0; i < Math.Min(n, gids.Length); i++) gids[i] = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4));
        return gids;
    }

    private static byte[] Inflate(Stream s)
    {
        using (s)
        {
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    private static uint[] ParseCsv(string text, int expectedCount)
    {
        var list = expectedCount > 0 ? new List<uint>(expectedCount) : [];
        var span = text.AsSpan();
        while (!span.IsEmpty)
        {
            int comma = span.IndexOf(',');
            var token = (comma < 0 ? span : span[..comma]).Trim();
            if (!token.IsEmpty) list.Add(uint.Parse(token, NumberStyles.Integer, CultureInfo.InvariantCulture));
            if (comma < 0) break;
            span = span[(comma + 1)..];
        }
        if (expectedCount > 0 && list.Count < expectedCount) list.AddRange(Enumerable.Repeat(0u, expectedCount - list.Count));
        return [.. list];
    }
}
