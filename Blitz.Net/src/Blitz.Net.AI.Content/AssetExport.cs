using System.Text;
using System.Text.Json;
using Blitz.Net.Graphics;

namespace Blitz.Net.AI.Content;

/// <summary>
/// Writes generated assets to disk in the formats the engine and editor read: PNG images, the
/// <see cref="TextureAtlas.ToJson"/> atlas format, plus small JSON side files describing animations and tilesets.
/// </summary>
public static class AssetExport
{
    /// <summary>Saves a PNG, creating the folder. Returns the full path.</summary>
    public static string SavePng(Texture2D image, string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        image.SavePng(full);
        return full;
    }

    /// <summary>
    /// Saves <c>name.png</c> (the atlas texture), <c>name.atlas.json</c> (regions) and <c>name.anims.json</c>
    /// (animation name → frame regions, fps, loop). Returns the written paths.
    /// </summary>
    public static IReadOnlyList<string> SaveSpriteSheet(GeneratedSpriteSheet sheet, string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string png = SavePng(sheet.Atlas.Texture, Path.Combine(directory, name + ".png"));
        string atlas = Path.Combine(directory, name + ".atlas.json");
        File.WriteAllText(atlas, sheet.Atlas.ToJson());
        string anims = Path.Combine(directory, name + ".anims.json");
        File.WriteAllText(anims, AnimationsJson(sheet, name + ".png"));
        return [png, Path.GetFullPath(atlas), Path.GetFullPath(anims)];
    }

    /// <summary>Saves <c>name.png</c> and <c>name.tileset.json</c> (tile size, columns, mode, count).</summary>
    public static IReadOnlyList<string> SaveTileset(GeneratedTileset tileset, string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string png = SavePng(tileset.Sheet, Path.Combine(directory, name + ".png"));
        string json = Path.Combine(directory, name + ".tileset.json");
        using (var ms = new MemoryStream())
        {
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("image", name + ".png");
                w.WriteNumber("tileSize", tileset.TileSize);
                w.WriteNumber("columns", tileset.Columns);
                w.WriteString("mode", tileset.Mode.ToString());
                w.WriteNumber("count", TerrainComposer.TileCount(tileset.Mode));
                w.WriteNumber("firstTileId", 1);
                w.WriteEndObject();
            }
            File.WriteAllText(json, Encoding.UTF8.GetString(ms.ToArray()));
        }
        return [png, Path.GetFullPath(json)];
    }

    internal static string AnimationsJson(GeneratedSpriteSheet sheet, string image)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("image", image);
            w.WriteStartObject("animations");
            foreach (var (name, anim) in sheet.Animations)
            {
                w.WriteStartObject(name);
                w.WriteNumber("fps", anim.Durations.Length > 0 ? 1f / anim.Durations[0] : 10f);
                w.WriteString("loop", anim.Loop.ToString());
                w.WriteStartArray("frames");
                for (int i = 0; i < anim.Frames.Length; i++) w.WriteStringValue($"{name}_{i}");
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
