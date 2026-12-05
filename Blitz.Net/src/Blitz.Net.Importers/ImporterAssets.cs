using System.Text;
using Blitz.Net.Assets;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Skeletal;
using Blitz.Net.Importers.Tiled;

namespace Blitz.Net.Importers;

/// <summary>Registers the importers as <see cref="AssetManager"/> loaders.</summary>
public static class ImporterAssets
{
    /// <summary>
    /// Adds loaders for:
    /// <list type="bullet">
    /// <item><see cref="TiledMap"/> and <see cref="TiledImport"/>: <c>.tmj</c>/<c>.json</c>/<c>.tmx</c> maps (external tilesets and images
    /// resolve through the same asset manager).</item>
    /// <item><see cref="AsepriteSprite"/>: <c>.aseprite</c>/<c>.ase</c> binaries or Aseprite JSON exports (sheet PNG from <c>meta.image</c>).</item>
    /// <item><see cref="RigData"/>: Spine JSON (atlas = same name with <c>.atlas</c>) or DragonBones <c>*_ske.json</c>
    /// (atlas = <c>*_tex.json</c>), detected from the content.</item>
    /// </list>
    /// </summary>
    /// <example><code>
    /// var assets = new AssetManager().AddDirectory("Content").RegisterImporters();
    /// var level  = assets.Load&lt;TiledImport&gt;("levels/level1.tmj").BuildScene();
    /// var hero   = assets.Load&lt;AsepriteSprite&gt;("sprites/hero.aseprite").CreateSprite("run");
    /// var rig    = new RigSkeleton(assets.Load&lt;RigData&gt;("rigs/knight.json"));
    /// </code></example>
    public static AssetManager RegisterImporters(this AssetManager assets, TiledImportOptions? tiledOptions = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var ctx = ImportContext.FromAssets(assets);
        assets.RegisterLoader((s, path, _) => TiledReader.Parse(ReadAll(s), path, ctx));
        assets.RegisterLoader((s, path, am) => TiledImport.Create(am.Load<TiledMap>(path), tiledOptions));
        assets.RegisterLoader((s, path, _) =>
        {
            var bytes = ReadAll(s);
            if (bytes.Length >= 6 && bytes[4] == 0xE0 && bytes[5] == 0xA5) return AsepriteImporter.Import(AsepriteFile.Read(bytes));
            return AsepriteImporter.LoadSheet(path, new ImportContext(p => p == path ? new MemoryStream(bytes) : ctx.Open(p), ctx.TextureLoader));
        });
        assets.RegisterLoader((s, path, _) =>
        {
            var bytes = ReadAll(s);
            bool dragonBones = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096)).Contains("\"armature\"", StringComparison.Ordinal);
            if (dragonBones)
            {
                string atlas = path.EndsWith("_ske.json", StringComparison.OrdinalIgnoreCase) ? path[..^"_ske.json".Length] + "_tex.json" : Path.ChangeExtension(path, null) + "_tex.json";
                return DragonBonesImporter.Parse(bytes, RigAtlas.LoadDragonBonesAtlas(atlas.Replace('\\', '/'), ctx));
            }
            return SpineImporter.Parse(bytes, RigAtlas.LoadSpineAtlas(Path.ChangeExtension(path, ".atlas").Replace('\\', '/'), ctx), Path.GetFileNameWithoutExtension(path));
        });
        return assets;
    }

    private static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
