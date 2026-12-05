using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using Blitz.Net.Assets;
using Blitz.Net.Graphics;
using Blitz.Net.Importers.Tiled;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Importers.Tests;

public class TiledTests
{
    private static TiledMap Level() => TiledReader.Load(TestAssets.Get("level.tmj"));

    [Fact]
    public void ReadsSampleLevelStructure()
    {
        var map = Level();
        Assert.Equal(TiledOrientation.Orthogonal, map.Orientation);
        Assert.Equal(40, map.Width);
        Assert.Equal(23, map.Height);
        Assert.Equal(16, map.TileWidth);
        Assert.Equal("Sunset Meadow", map.Properties.GetString("title"));
        Assert.Equal(900f, map.Properties.GetFloat("gravity"));
        Assert.Equal(new Color(0x16, 0x13, 0x2e), map.BackgroundColor);
        Assert.Equal(["Sky", "Hills", "Ground", "Decor", "Spawns", "Front"], map.Layers.Select(l => l.Name));
        Assert.Equal(7, map.AllLayers().Count());
        var ts = Assert.Single(map.Tilesets);
        Assert.Equal(1, ts.FirstGid);
        Assert.EndsWith("tiles.tsj", ts.Source);
        Assert.NotNull(ts.Image);
        Assert.Equal(16, ts.Columns);
        Assert.Equal(4, ts.Tiles[18].Animation.Count);
        var hills = Assert.IsType<TiledImageLayer>(map.FindLayer("Hills"));
        Assert.True(hills.RepeatX);
        Assert.Equal(new Vector2(0.5f, 0.8f), hills.Parallax);
        Assert.NotNull(hills.Image);
    }

    [Fact]
    public void DecodesCsvAndZlibLayers()
    {
        var map = Level();
        var ground = Assert.IsType<TiledTileLayer>(map.FindLayer("Ground"));
        Assert.Equal(16u, ground.GetGid(0, 22));   // fully surrounded ground: mask 15 → local 15
        Assert.Equal(15u, ground.GetGid(0, 16));   // hill top-left: open to the north → mask 14
        Assert.Equal(19u, ground.GetGid(17, 19));  // water
        Assert.Equal(0u, ground.GetGid(5, 5));
        var decor = Assert.IsType<TiledTileLayer>(map.FindLayer("Decor"));
        Assert.Equal("base64", decor.Encoding);
        Assert.Equal("zlib", decor.Compression);
        var gids = new List<uint>();
        decor.ForEachTile((_, _, g) => gids.Add(g));
        Assert.NotEmpty(gids);
        Assert.Contains(gids, g => (g & TiledGid.FlippedHorizontally) != 0);
    }

    [Fact]
    public void ConvertsTilesWithFlagsAnimationsAndProperties()
    {
        var import = TiledImport.Create(Level());
        var set = import.TileSet;
        Assert.Equal(TileFlags.Solid | TileFlags.Opaque, set.GetFlags(import.GetTileId(16)));     // ground: bool properties
        Assert.Equal(TileFlags.Solid, set.GetFlags(import.GetTileId(17)));                         // stone: solid
        Assert.Equal(TileFlags.Solid, set.GetFlags(import.GetTileId(18)));                         // brick: class "solid"
        Assert.Equal(TileFlags.OneWay, set.GetFlags(import.GetTileId(27)));                        // plank
        Assert.Equal(TileFlags.Hazard, set.GetFlags(import.GetTileId(28)));                        // spikes
        Assert.Equal(TileFlags.Solid, set.GetFlags(import.GetTileId(31)));                         // sand: collision shape
        Assert.Equal(TileFlags.Solid | TileFlags.Opaque, set.GetFlags(import.GetTileId(33)));     // "flags" string
        Assert.Equal(TileFlags.Climbable, set.GetFlags(import.GetTileId(34)));                     // ladder

        var water = set[import.GetTileId(19)];
        Assert.True(water.IsAnimated);
        Assert.Equal(4, water.AnimationFrames!.Length);
        Assert.Equal(1000f / 150f, water.AnimationFps, 3);
        Assert.Equal("4", water.Properties!["navcost"]);
        Assert.Equal(4, water.NavCost);
        Assert.Equal("water", water.Properties["class"]);

        // Uneven durations (200, 100, 200, 100 ms) become frames repeated at the 100 ms GCD.
        var lava = set[import.GetTileId(23)];
        Assert.Equal(6, lava.AnimationFrames!.Length);
        Assert.Equal(10f, lava.AnimationFps, 3);
        Assert.Equal(TileFlags.Hazard, lava.Flags);

        var groundMap = import.GetTileMap("Ground")!;
        Assert.True(groundMap.IsSolid(0, 22));
        Assert.False(groundMap.IsSolid(17, 19));
        Assert.Equal(3, import.TileLayers.Count);
    }

    [Fact]
    public void FlippedGidsBecomeMirroredVariants()
    {
        var tex = new Texture2D(2, 2);
        tex.SetPixel(0, 0, Color.Red); tex.SetPixel(1, 0, Color.Green); tex.SetPixel(0, 1, Color.Blue); tex.SetPixel(1, 1, Color.White);
        var region = new TextureRegion(tex);
        var h = TiledImport.Flip(region, TiledGid.FlippedHorizontally);
        Assert.Equal(Color.Green.Premultiplied(), TestAssets.Pixel(h, 0, 0));
        var v = TiledImport.Flip(region, TiledGid.FlippedVertically);
        Assert.Equal(Color.Blue.Premultiplied(), TestAssets.Pixel(v, 0, 0));
        var d = TiledImport.Flip(region, TiledGid.FlippedDiagonally);
        Assert.Equal(Color.Blue.Premultiplied(), TestAssets.Pixel(d, 1, 0)); // transpose
        // Diagonal + horizontal = rotate 90° clockwise: top-left becomes what was bottom-left.
        var cw = TiledImport.Flip(region, TiledGid.FlippedDiagonally | TiledGid.FlippedHorizontally);
        Assert.Equal(Color.Blue.Premultiplied(), TestAssets.Pixel(cw, 0, 0));
        Assert.Equal(Color.Red.Premultiplied(), TestAssets.Pixel(cw, 1, 0));

        var import = TiledImport.Create(Level());
        ushort plain = import.GetTileId(29), flipped = import.GetTileId(29 | TiledGid.FlippedHorizontally);
        Assert.NotEqual(plain, flipped);
        Assert.Equal(flipped, import.GetTileId(29 | TiledGid.FlippedHorizontally));
    }

    [Fact]
    public void ReadsObjectsOfEveryShape()
    {
        var map = Level();
        var layer = Assert.IsType<TiledObjectLayer>(map.FindLayer("Spawns"));
        Assert.Equal(new Color(0x5e, 0xe6, 0xd0), layer.Color);
        var hero = layer.Objects.Single(o => o.Name == "HeroSpawn");
        Assert.Equal(TiledObjectShape.Point, hero.Shape);
        Assert.Equal("player", hero.Class);
        Assert.Equal(new Vector2(150, 304), hero.Position);
        Assert.Equal("run", hero.Properties.GetString("animation"));
        Assert.Equal(12, layer.Objects.Count(o => o.Class == "coin"));
        var slime = layer.Objects.First(o => o.Class == "slime");
        Assert.Equal(TiledObjectShape.Rectangle, slime.Shape);
        Assert.Equal(new Color(255, 110, 199), slime.Properties.GetColor("color", Color.Black));
        Assert.Equal(28f, slime.Properties.GetFloat("speed"));
        Assert.Equal(TiledObjectShape.Ellipse, layer.Objects.Single(o => o.Name == "Splash").Shape);
        var poly = layer.Objects.Single(o => o.Name == "HillTop");
        Assert.Equal(TiledObjectShape.Polygon, poly.Shape);
        Assert.Equal(4, poly.Points.Length);
        Assert.Equal(new Rect(0, 256, 144, 32), poly.Bounds);
        Assert.Equal(TiledObjectShape.Polyline, layer.Objects.Single(o => o.Name == "OwlPath").Shape);
        var sign = layer.Objects.Single(o => o.Name == "Sign");
        Assert.Equal(TiledObjectShape.Text, sign.Shape);
        Assert.Equal("Made in Tiled", sign.Text!.Text);
    }

    [Fact]
    public void BuildsSceneWithFactoriesLayersAndGroups()
    {
        var import = TiledImport.Create(Level());
        int coins = 0;
        var options = new TiledSceneOptions { DebugDrawObjects = true }
            .On("coin", (obj, ctx) => { coins++; return new Node2D("Coin"); })
            .On("zone", (_, _) => null);
        var root = import.BuildScene(options);
        Assert.Equal(12, coins);
        var coinNodes = root.FindObjects("coin").Cast<Node2D>().ToList();
        Assert.Equal(12, coinNodes.Count);
        Assert.Equal(new Vector2(280, 262), coinNodes[0].Position); // placed at the object when left at zero
        Assert.Equal("coin", coinNodes[0].Meta["tiled.class"]);
        Assert.Empty(root.FindObjects("zone"));
        var slime = root.FindObjects("slime").First();
        Assert.IsType<TiledObjectNode>(slime);
        Assert.Equal("#ffff6ec7", slime.Meta["color"]);

        Assert.NotNull(root.GetLayerNode("Ground"));
        var overlay = root.GetLayerNode("Overlay")!;
        Assert.Equal(new Vector2(0, 2), ((Node2D)overlay.Parent!).Position);
        Assert.Equal(217, overlay.Modulate.A); // 0.85 opacity
        Assert.Equal(2, CountNodes<TiledImageLayerNode>(root));
        Assert.Equal(3, CountNodes<TileMapNode>(root));
    }

    private static int CountNodes<T>(Node n) => (n is T ? 1 : 0) + n.Children.Sum(CountNodes<T>);

    [Fact]
    public void RendersImportedLevelHeadless()
    {
        var game = new LevelGame();
        game.RunHeadless(3);
        int opaque = game.Framebuffer.Pixels.Count(p => p >> 24 == 255);
        Assert.Equal(game.Framebuffer.Pixels.Length, opaque);
        // Ground row should not be the sky colour.
        Assert.NotEqual(game.Framebuffer.Pixels[340 * game.Framebuffer.Width + 5], game.Framebuffer.Pixels[20 * game.Framebuffer.Width + 5]);
    }

    private sealed class LevelGame() : Game(new GameSettings { Width = 640, Height = 368 })
    {
        protected override void Initialize()
        {
            Scene = new SceneTree();
            Scene.Root.AddChild(TiledImport.Create(Level()).BuildScene());
            Camera.Position = new Vector2(320, 184);
        }
    }

    // ------------------------------------------------------------------ TMX + external TSX + every encoding

    private static string Base64(uint[] gids, string? compression)
    {
        var raw = new byte[gids.Length * 4];
        for (int i = 0; i < gids.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(i * 4), gids[i]);
        if (compression == null) return Convert.ToBase64String(raw);
        using var ms = new MemoryStream();
        using (Stream z = compression == "gzip" ? new GZipStream(ms, CompressionLevel.Fastest, true) : new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(raw);
        return Convert.ToBase64String(ms.ToArray());
    }

    private static MemorySource TmxFiles(string mapXml)
    {
        var src = new MemorySource();
        var sheet = new Texture2D(32, 32);
        sheet.Clear(Color.Red);
        src.Add("maps/tiles.png", TestAssets.Png(sheet));
        src.Add("maps/inline.png", TestAssets.Png(sheet));
        src.Add("bg.png", TestAssets.Png(new Texture2D(8, 8)));
        src.Add("maps/sets/set.tsx", """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" name="ext" tilewidth="16" tileheight="16" tilecount="4" columns="2">
             <tileoffset x="0" y="2"/>
             <image source="../tiles.png" width="32" height="32"/>
             <tile id="0" type="wall"><properties><property name="solid" type="bool" value="true"/></properties></tile>
             <tile id="3"><animation><frame tileid="2" duration="100"/><frame tileid="3" duration="100"/></animation></tile>
            </tileset>
            """);
        src.Add("maps/level.tmx", mapXml);
        return src;
    }

    [Fact]
    public void ReadsTmxWithExternalTsxAndAllEncodings()
    {
        uint[] gz = [1, 0, 0, 2, 0, 0];
        string xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <map version="1.10" orientation="orthogonal" renderorder="right-down" width="3" height="2" tilewidth="16" tileheight="16" infinite="0" backgroundcolor="#80112233">
             <properties>
              <property name="music" value="theme.ogg"/>
              <property name="notes">line one
            line two</property>
              <property name="stats" type="class" propertytype="Stats"><properties><property name="hp" type="int" value="3"/></properties></property>
             </properties>
             <tileset firstgid="1" source="sets/set.tsx"/>
             <tileset firstgid="101" name="inline" tilewidth="16" tileheight="16" tilecount="4" columns="2">
              <image source="inline.png" width="32" height="32"/>
              <tile id="1"><properties><property name="hazard" type="bool" value="true"/></properties></tile>
             </tileset>
             <layer id="1" name="csv" width="3" height="2" opacity="0.5" tintcolor="#ff8080">
              <data encoding="csv">1,2,0,
            101,102,2147483649</data>
             </layer>
             <layer id="2" name="gzip" width="3" height="2"><data encoding="base64" compression="gzip">{Base64(gz, "gzip")}</data></layer>
             <layer id="3" name="zlib" width="3" height="2"><data encoding="base64" compression="zlib">{Base64(gz, "zlib")}</data></layer>
             <layer id="4" name="raw" width="3" height="2"><data encoding="base64">{Base64(gz, null)}</data></layer>
             <layer id="5" name="xml" width="3" height="2"><data><tile gid="4"/><tile/><tile/><tile/><tile/><tile gid="1"/></data></layer>
             <group id="6" name="g" offsetx="5" offsety="1" opacity="0.5" parallaxx="0.5" visible="0">
              <objectgroup id="7" name="objs" color="#00ff00">
               <object id="1" name="p" type="spawn" x="10" y="20"><properties><property name="hp" type="int" value="7"/></properties><point/></object>
               <object id="2" x="0" y="0" width="10" height="5"><ellipse/></object>
               <object id="3" x="1" y="2"><polygon points="0,0 10,0 5,8"/></object>
               <object id="4" x="0" y="0" width="64" height="16"><text wrap="1" color="#ff0000" pixelsize="12">Hello</text></object>
               <object id="5" gid="2147483650" x="16" y="32" width="32" height="32" rotation="90"/>
               <object id="6" x="2" y="3"><polyline points="0,0 4,4"/></object>
              </objectgroup>
             </group>
             <imagelayer id="8" name="bg" repeatx="1"><image source="../bg.png" width="8" height="8"/></imagelayer>
            </map>
            """;
        var ctx = ImportContext.FromMemory(TmxFiles(xml));
        var map = TiledReader.Load("maps/level.tmx", ctx);

        Assert.Equal("theme.ogg", map.Properties.GetString("music"));
        Assert.Contains("line two", map.Properties.GetString("notes"));
        Assert.True(map.Properties.TryGet("stats", out var stats));
        Assert.Equal(3, stats.Members!.GetInt("hp"));
        Assert.Equal("3", map.Properties.ToDictionary()["stats.hp"]);
        Assert.Equal(new Color(0x11, 0x22, 0x33, 0x80), map.BackgroundColor);
        Assert.Equal(2, map.Tilesets.Count);
        Assert.Equal("maps/sets/set.tsx", map.Tilesets[0].Source);
        Assert.Equal(new Vector2(0, 2), map.Tilesets[0].TileOffset);
        Assert.NotNull(map.Tilesets[0].Image);
        Assert.Equal("wall", map.Tilesets[0].Tiles[0].Class);

        var csv = (TiledTileLayer)map.FindLayer("csv")!;
        Assert.Equal([1u, 2u, 0u, 101u, 102u, 2147483649u], csv.Data!);
        Assert.Equal(0.5f, csv.Opacity);
        Assert.Equal(new Color(255, 128, 128), csv.Tint);
        foreach (var name in new[] { "gzip", "zlib", "raw" }) Assert.Equal(gz, ((TiledTileLayer)map.FindLayer(name)!).Data!);
        Assert.Equal([4u, 0u, 0u, 0u, 0u, 1u], ((TiledTileLayer)map.FindLayer("xml")!).Data!);

        var group = (TiledGroupLayer)map.FindLayer("g")!;
        Assert.False(group.Visible);
        var objs = (TiledObjectLayer)group.Layers[0];
        Assert.Same(group, objs.Parent);
        Assert.Equal(new Vector2(5, 1), objs.EffectiveOffset);
        Assert.Equal(0.5f, objs.EffectiveOpacity);
        Assert.Equal(new Vector2(0.5f, 1), objs.EffectiveParallax);
        Assert.False(objs.EffectiveVisible);
        Assert.Equal([TiledObjectShape.Point, TiledObjectShape.Ellipse, TiledObjectShape.Polygon, TiledObjectShape.Text, TiledObjectShape.Tile, TiledObjectShape.Polyline], objs.Objects.Select(o => o.Shape));
        Assert.Equal(7, objs.Objects[0].Properties.GetInt("hp"));
        Assert.Equal(new Vector2(5, 8), objs.Objects[2].Points[2]);
        Assert.Equal("Hello", objs.Objects[3].Text!.Text);
        Assert.True(objs.Objects[3].Text!.Wrap);
        Assert.Equal(12, objs.Objects[3].Text!.PixelSize);
        Assert.Equal(2u, TiledGid.Id(objs.Objects[4].Gid));
        Assert.Equal(new Rect(16, 0, 32, 32), objs.Objects[4].Bounds);
        var img = (TiledImageLayer)map.FindLayer("bg")!;
        Assert.True(img.RepeatX);
        Assert.NotNull(img.Image);

        var import = TiledImport.Create(map);
        Assert.Equal(TileFlags.Solid, import.TileSet.GetFlags(import.GetTileId(1)));
        Assert.Equal(TileFlags.Hazard, import.TileSet.GetFlags(import.GetTileId(102)));
        Assert.True(import.TileSet[import.GetTileId(4)].IsAnimated);
        Assert.Equal("wall", import.TileSet[import.GetTileId(1)].Properties!["class"]);
        var csvMap = import.GetTileMap("csv")!;
        Assert.NotEqual(csvMap.GetTile(0, 0), csvMap.GetTile(2, 1)); // flipped variant of the same gid
        var scene = import.BuildScene();
        var tileObj = Assert.IsType<Sprite2D>(scene.FindObjects("").Single(n => n is Sprite2D));
        Assert.Equal(90f, tileObj.RotationDegrees, 3);
        Assert.Equal(new Vector2(2, 2), tileObj.Scale);
        Assert.Equal(new Vector2(0, 2), scene.GetLayerNode("csv")!.Position); // tileset tile offset
    }

    [Fact]
    public void ReadsInfiniteJsonMapIntoChunks()
    {
        var src = new MemorySource();
        var sheet = new Texture2D(32, 16);
        src.Add("tiles.png", TestAssets.Png(sheet));
        src.Add("inf.tmj", $$"""
            {
              "type": "map", "orientation": "orthogonal", "infinite": true,
              "width": 16, "height": 16, "tilewidth": 16, "tileheight": 16,
              "tilesets": [{ "firstgid": 1, "name": "t", "tilewidth": 16, "tileheight": 16, "tilecount": 2, "columns": 2,
                             "image": "tiles.png", "imagewidth": 32, "imageheight": 16 }],
              "layers": [
                { "type": "tilelayer", "id": 1, "name": "inf", "startx": -16, "starty": 0, "width": 32, "height": 16, "visible": true, "opacity": 1,
                  "chunks": [
                    { "x": -16, "y": 0, "width": 16, "height": 16, "data": [{{string.Join(",", Enumerable.Range(0, 256).Select(i => i == 0 ? "2" : "0"))}}] },
                    { "x": 0, "y": 0, "width": 16, "height": 16, "data": "{{Base64(Enumerable.Range(0, 256).Select(i => i == 17 ? 1u : 0u).ToArray(), null)}}" }
                  ] }
              ]
            }
            """);
        var map = TiledReader.Load("inf.tmj", ImportContext.FromMemory(src));
        Assert.True(map.Infinite);
        var layer = (TiledTileLayer)map.Layers[0];
        Assert.Null(layer.Data);
        Assert.Equal(2, layer.Chunks.Count);
        Assert.Equal(2u, layer.GetGid(-16, 0));
        Assert.Equal(1u, layer.GetGid(1, 1));
        var import = TiledImport.Create(map);
        var tm = import.TileLayers[0].Map;
        Assert.NotEqual(0, tm.GetTile(-16, 0));
        Assert.NotEqual(0, tm.GetTile(1, 1));
        Assert.Equal(0, tm.GetTile(0, 0));
        Assert.True(tm.ChunkCount >= 2);
    }

    [Fact]
    public void ZstdIsReportedAsUnsupported()
    {
        var ex = Assert.Throws<NotSupportedException>(() => TiledData.Decode("AAAA", "base64", "zstd", 1));
        Assert.Contains("zstd", ex.Message);
    }

    [Fact]
    public void NonOrthogonalMapsAreRejectedUnlessAllowed()
    {
        var src = new MemorySource();
        src.Add("iso.tmj", """{ "orientation": "isometric", "width": 1, "height": 1, "tilewidth": 32, "tileheight": 16, "layers": [] }""");
        var ctx = ImportContext.FromMemory(src);
        Assert.Throws<NotSupportedException>(() => TiledReader.Load("iso.tmj", ctx));
        Assert.Equal(TiledOrientation.Isometric, TiledReader.Load("iso.tmj", ctx, new TiledReadOptions { AllowNonOrthogonal = true }).Orientation);
    }

    [Fact]
    public void ResolvesRelativePaths()
    {
        Assert.Equal("maps/sets/a.tsx", ImportContext.Resolve("maps/level.tmx", "sets/a.tsx"));
        Assert.Equal("img/x.png", ImportContext.Resolve("maps/level.tmx", "../img/x.png"));
        Assert.Equal("x.png", ImportContext.Resolve("level.tmx", "./x.png"));
        Assert.Equal("C:/game/img/x.png", ImportContext.Resolve("C:/game/maps/l.tmx", "../img/x.png"));
    }
}
