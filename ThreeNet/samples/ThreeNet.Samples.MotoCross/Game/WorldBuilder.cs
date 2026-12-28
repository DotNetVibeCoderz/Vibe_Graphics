using System.Numerics;
using ThreeNet;

namespace MotoCross.Game;

/// <summary>
/// Builds the motocross circuit showcasing Three.Net's full game graphics stack:
/// Image Flare photo textures + height/parallax/displacement maps, Blender 3D
/// assets (truss start arch, translucent pit tents and feather flags), projected
/// track decals, wet reflective puddles (SSR + local reflection probe), a baked
/// lightmap paddock wall, subsurface-scattered foliage and LOD trees.
/// </summary>
public sealed class WorldBuilder(Scene scene, TerrainField terrain)
{
    private readonly Scene _scene = scene;
    private readonly TerrainField _terrain = terrain;
    private readonly Track _track = terrain.Track;
    private readonly Random _random = new(20260916);

    /// <summary>Street lamps and floodlights, switched on for the dusk/night presets.</summary>
    public List<Node> NightLights { get; } = [];

    /// <summary>Marker flags lining the track.</summary>
    public List<Node> Flags { get; } = [];

    /// <summary>Local reflection probe node anchored above the start/finish paddock.</summary>
    public Node? StartReflectionProbe { get; private set; }

    /// <summary>Paddock concrete wall eligible for baked lightmap generation.</summary>
    public Node? PaddockWallNode { get; private set; }

    /// <summary>Material of <see cref="PaddockWallNode"/> receiving the baked lightmap.</summary>
    public Material? PaddockWallMaterial { get; private set; }

    /// <summary>Image Flare tire-skid decal texture reused for live drift tracks.</summary>
    public Texture? SkidDecalTexture { get; private set; }

    public Node? SkyDome { get; private set; }

    public Material? SkyMaterial { get; private set; }

    private static string TexturePath(string file) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Textures", file);

    private Texture? TryLoadTexture(string file, bool srgb, WrapMode wrap = WrapMode.Repeat)
    {
        string path = TexturePath(file);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            Texture tex = _scene.LoadTexture(path, srgb);
            tex.SetSampler(wrap, wrap, linearFilter: true, mipmaps: true, anisotropy: 8);
            return tex;
        }
        catch (ThreeNetException)
        {
            return null;
        }
    }

    public void Build()
    {
        (Texture procDirt, Texture dirtNormal) = ProceduralTextures.Dirt(_scene);
        (Texture procGrass, Texture grassNormal) = ProceduralTextures.Grass(_scene);
        (Texture concrete, Texture concreteNormal) = ProceduralTextures.Concrete(_scene);

        // Prefer Image Flare photo textures + height maps when present, falling back cleanly.
        Texture dirtAlbedo = TryLoadTexture("dirt-photo.png", srgb: true) ?? procDirt;
        Texture? dirtHeight = TryLoadTexture("dirt-height.png", srgb: false);
        Texture grassAlbedo = TryLoadTexture("grass-photo.png", srgb: true) ?? procGrass;
        Texture? grassHeight = TryLoadTexture("grass-height.png", srgb: false);

        // Pack roughness/metallic/AO maps with TextureTools (demonstrates PBR channel packing).
        Texture dirtMr = CreatePackedPbrMap(roughnessMin: 185, roughnessMax: 245, metallic: 0, seed: 11);
        Texture grassMr = CreatePackedPbrMap(roughnessMin: 200, roughnessMax: 250, metallic: 0, seed: 23);

        Material grassMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 1f) with
        {
            BaseColorMap = grassAlbedo,
            NormalMap = grassNormal,
            MetallicRoughnessMap = grassMr,
            HeightMap = grassHeight,
            DisplacementScale = grassHeight is not null ? 0.06f : 0f,
            DisplacementBias = 0.90f,
            NormalScale = 0.9f,
            UvScale = new Vector2(28f, 28f),
        });
        Material dirtMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.95f, 0.78f, 0.62f, 1f), 0f, 1f) with
        {
            BaseColorMap = dirtAlbedo,
            NormalMap = dirtNormal,
            MetallicRoughnessMap = dirtMr,
            HeightMap = dirtHeight,
            ParallaxScale = dirtHeight is not null ? 0.030f : 0f,
            ParallaxSteps = 12,
            NormalScale = 1.35f,
            UvScale = Vector2.One,
        });
        Material concreteMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.85f) with
        {
            BaseColorMap = concrete,
            NormalMap = concreteNormal,
            UvScale = new Vector2(2f, 2f),
        });

        ModelLibrary models = new(_scene);
        BuildLandscape(grassMaterial);
        BuildTrackRibbon(dirtMaterial);
        BuildWetPuddles();
        BuildTrackDecals();
        BuildTrackEdges(concreteMaterial);
        BuildScenery(models, concreteMaterial);
        BuildStartGate(models, concreteMaterial);
        BuildPaddockArea(models, concreteMaterial);
        BuildReflectionProbe();
    }

    private Texture CreatePackedPbrMap(byte roughnessMin, byte roughnessMax, byte metallic, int seed)
    {
        const int sz = 128;
        byte[] rough = new byte[sz * sz];
        byte[] metal = new byte[sz * sz];
        byte[] ao = new byte[sz * sz];
        for (int y = 0; y < sz; y++)
        {
            for (int x = 0; x < sz; x++)
            {
                float n = Noise.Fbm(x * 0.08f, y * 0.08f, 3, 1f, seed);
                int idx = (y * sz) + x;
                rough[idx] = (byte)Math.Clamp((int)(roughnessMin + (n * (roughnessMax - roughnessMin))), 0, 255);
                metal[idx] = metallic;
                ao[idx] = (byte)Math.Clamp((int)(180 + (n * 75)), 0, 255);
            }
        }

        byte[] packed = TextureTools.PackMetallicRoughness(sz, sz, rough, metal, ao);
        Texture tex = _scene.CreateTexture(sz, sz, packed, TextureFormat.Rgba8Unorm);
        tex.SetSampler(WrapMode.Repeat, WrapMode.Repeat, linearFilter: true, mipmaps: true, anisotropy: 4);
        return tex;
    }

    /// <summary>Coarse landscape grid; the track corridor is lowered slightly so
    /// the finer ribbon mesh always wins the depth test.</summary>
    private void BuildLandscape(Material material)
    {
        const int resolution = 192;
        const float half = TerrainField.WorldSize * 0.5f;
        float step = TerrainField.WorldSize / resolution;

        MeshBuilder builder = new();
        for (int z = 0; z <= resolution; z++)
        {
            for (int x = 0; x <= resolution; x++)
            {
                float wx = -half + (x * step);
                float wz = -half + (z * step);
                GroundSample ground = _terrain.Sample(wx, wz);
                float trackBand = 1f - Math.Clamp((ground.Distance - (Track.HalfWidth + Track.ShoulderWidth - 0.5f)) / 2.4f, 0f, 1f);
                float y = ground.Height - (trackBand * 0.45f) - 0.03f;
                builder.Add(
                    new Vector3(wx, y, wz),
                    Vector3.UnitY,
                    new Vector2(x / (float)resolution, z / (float)resolution));
            }
        }

        for (int z = 0; z < resolution; z++)
        {
            for (int x = 0; x < resolution; x++)
            {
                uint a = (uint)((z * (resolution + 1)) + x);
                uint b = a + 1;
                uint c = a + (uint)resolution + 2;
                uint d = a + (uint)resolution + 1;
                builder.Quad(a, d, c, b);
            }
        }

        Geometry geometry = builder.Build(_scene, computeNormals: true);
        Node node = _scene.AddMesh(geometry, material, name: "landscape");
        node.CastShadow = false;
    }

    /// <summary>High resolution ribbon following the centreline, carrying the
    /// jumps, whoops and berms the bike actually rides.</summary>
    private void BuildTrackRibbon(Material material)
    {
        const int lateralSteps = 10;
        int samples = _track.Samples.Count;
        float width = Track.HalfWidth + Track.ShoulderWidth;

        MeshBuilder builder = new();
        for (int i = 0; i <= samples; i++)
        {
            float distance = i / (float)samples * _track.Length;
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));

            for (int j = 0; j <= lateralSteps; j++)
            {
                float lateral = ((j / (float)lateralSteps) - 0.5f) * 2f * width;
                Vector3 position = centre + (right * lateral);
                GroundSample ground = _terrain.Sample(position.X, position.Z);
                float edgeDrop = (j == 0 || j == lateralSteps) ? -0.10f : 0.04f;
                builder.Add(
                    new Vector3(position.X, ground.Height + edgeDrop, position.Z),
                    Vector3.UnitY,
                    new Vector2((lateral / 3f) + 0.5f, distance / 6f));
            }
        }

        for (int i = 0; i < samples; i++)
        {
            for (int j = 0; j < lateralSteps; j++)
            {
                uint a = (uint)((i * (lateralSteps + 1)) + j);
                uint b = a + 1;
                uint c = a + (uint)lateralSteps + 2;
                uint d = a + (uint)lateralSteps + 1;
                builder.Quad(a, d, c, b);
            }
        }

        Geometry geometry = builder.Build(_scene, computeNormals: true);
        Node node = _scene.AddMesh(geometry, material, name: "track");
        node.CastShadow = false;
    }

    /// <summary>Glossy muddy rainwater puddles along the track so SSR and the
    /// local reflection probe mirror the start arch, bike and sky.</summary>
    private void BuildWetPuddles()
    {
        Material puddleMat = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.05f, 0.045f, 0.038f, 1f), 0.18f, 0.05f) with
        {
            Clearcoat = 1f,
            ClearcoatRoughness = 0.03f,
            Reflectance = 0.9f,
        });
        Geometry disc = _scene.CreateCircleGeometry(1f, 24);

        (float Distance, float Lateral, float RadiusX, float RadiusZ)[] puddles =
        [
            (_track.Length - 2.2f, -2.1f, 1.8f, 2.8f),
            (4.5f, 1.8f, 2.2f, 3.2f),
            (18f, -1.4f, 2.4f, 3.6f),
            (_track.Length * 0.25f, 0.5f, 3.0f, 4.5f),
            (_track.Length * 0.52f, -1.0f, 2.6f, 4.0f),
            (_track.Length * 0.76f, 1.2f, 2.8f, 3.8f),
        ];

        for (int i = 0; i < puddles.Length; i++)
        {
            var (dist, lat, rx, rz) = puddles[i];
            Vector3 centre = _track.PositionAt(dist);
            Vector3 tangent = _track.TangentAt(dist);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            Vector3 pos = centre + (right * lat);
            GroundSample ground = _terrain.Sample(pos.X, pos.Z);
            float yaw = MathF.Atan2(tangent.X, tangent.Z);
            Node puddle = _scene.AddMesh(disc, puddleMat, name: $"puddle-{i}");
            puddle.Position = new Vector3(pos.X, ground.Height + 0.045f, pos.Z);
            puddle.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
            puddle.Scale = new Vector3(rx, rz, 1f);
            puddle.CastShadow = false;
        }
    }

    /// <summary>Projected screen-space decals using Image Flare textures:
    /// racing chevrons before jumps/corners and muddy tire skid trails.</summary>
    private void BuildTrackDecals()
    {
        Texture? chevronTex = TryLoadTexture("decal-chevron.png", srgb: true, WrapMode.ClampToEdge);
        SkidDecalTexture = TryLoadTexture("decal-skid.png", srgb: true, WrapMode.ClampToEdge);

        // Racing chevron decals along the start grid, start straight and approaching jumps/corners.
        List<float> chevronDistances = [_track.Length - 2.6f, 7f, 18f, 34f];
        foreach (TrackFeature feature in _track.Features)
        {
            chevronDistances.Add(MathF.Max(2f, feature.Start - 4f));
        }

        for (int i = 0; i < chevronDistances.Count; i++)
        {
            float dist = chevronDistances[i];
            Vector3 centre = _track.PositionAt(dist);
            Vector3 tangent = _track.TangentAt(dist);
            GroundSample ground = _terrain.Sample(centre.X, centre.Z);
            float yaw = MathF.Atan2(tangent.X, tangent.Z);

            // Decal projects along local Z; rotating X by -90 deg projects straight down onto terrain.
            // Chevron texture points +X, so yaw - PI/2 aligns it with track travel direction.
            Node decal = _scene.AddDecal(
                Decal.Default with
                {
                    BaseColor = chevronTex is not null ? Vector4.One : new Vector4(1f, 0.45f, 0.08f, 0.9f),
                    BaseColorMap = chevronTex,
                    Emissive = new Vector3(0.08f, 0.04f, 0.01f),
                    Opacity = 0.92f,
                    Roughness = 0.75f,
                    FadeAngle = 0.2f,
                    Size = new Vector3(3.6f, 3.6f, 2.2f),
                },
                new Vector3(centre.X, ground.Height + 0.1f, centre.Z),
                name: $"chevron-decal-{i}");
            decal.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw - (MathF.PI / 2f))
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
        }

        // Weathered knobby tire skid decals along the start grid, heavy braking zones and hairpins.
        if (SkidDecalTexture is not null)
        {
            List<(float Dist, float Lat)> skids =
            [
                (_track.Length - 5.2f, 1.3f),
                (3.0f, -1.1f),
            ];
            for (int i = 0; i < 14; i++)
            {
                skids.Add(((i * (_track.Length / 14f)) + 12f, ((i % 3) - 1) * 1.4f));
            }

            for (int i = 0; i < skids.Count; i++)
            {
                (float dist, float lateral) = skids[i];
                Vector3 centre = _track.PositionAt(dist);
                Vector3 tangent = _track.TangentAt(dist);
                Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
                Vector3 pos = centre + (right * lateral);
                GroundSample ground = _terrain.Sample(pos.X, pos.Z);
                float yaw = MathF.Atan2(tangent.X, tangent.Z);

                Node skid = _scene.AddDecal(
                    Decal.Default with
                    {
                        BaseColor = new Vector4(0.9f, 0.88f, 0.85f, 1f),
                        BaseColorMap = SkidDecalTexture,
                        Opacity = 0.78f,
                        Roughness = 0.65f,
                        FadeAngle = 0.2f,
                        Size = new Vector3(3.2f, 4.4f, 2.0f),
                    },
                    new Vector3(pos.X, ground.Height + 0.08f, pos.Z),
                    name: $"skid-decal-{i}");
                skid.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)
                    * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
            }
        }
    }

    /// <summary>Kerb blocks and hazard boards along the fast corners.</summary>
    private void BuildTrackEdges(Material concrete)
    {
        Texture hazard = ProceduralTextures.Hazard(_scene, new Vector3(0.75f, 0.12f, 0.07f), new Vector3(0.92f, 0.9f, 0.86f));
        Material hazardMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.7f) with
        {
            BaseColorMap = hazard,
            UvScale = new Vector2(2f, 1f),
            CullMode = CullMode.None,
        });
        Geometry board = _scene.CreateBoxGeometry(2.4f, 0.9f, 0.08f);
        Geometry post = _scene.CreateCylinderGeometry(0.06f, 0.07f, 1.1f, 6);
        Material postMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.25f, 0.24f, 0.23f, 1f), 0.1f, 0.8f));

        float spacing = 9f;
        for (float distance = 0f; distance < _track.Length; distance += spacing)
        {
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            float bank = MathF.Abs(_track.BankAt(distance));
            if (bank < 0.12f)
            {
                continue;
            }

            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 position = centre + (right * side * (Track.HalfWidth + 1.6f));
                GroundSample ground = _terrain.Sample(position.X, position.Z);
                Node node = _scene.AddMesh(board, hazardMaterial, name: "hazard");
                node.Position = new Vector3(position.X, ground.Height + 0.45f, position.Z);
                node.EulerAngles = new Vector3(0f, MathF.Atan2(tangent.X, tangent.Z), 0f);

                Node stake = _scene.AddMesh(post, postMaterial, name: "post");
                stake.Position = new Vector3(position.X, ground.Height + 0.55f, position.Z);
            }
        }

        Geometry tyre = _scene.CreateTorusGeometry(0.55f, 0.22f, 10, 20);
        Material rubber = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.05f, 0.05f, 0.06f, 1f), 0f, 0.9f));
        foreach (float distance in new[] { _track.Length * 0.27f, _track.Length * 0.72f })
        {
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            for (int i = -4; i <= 4; i++)
            {
                Vector3 position = centre + (right * (Track.HalfWidth + 2.2f)) + (tangent * i * 1.2f);
                GroundSample ground = _terrain.Sample(position.X, position.Z);
                for (int layer = 0; layer < 2; layer++)
                {
                    Node node = _scene.AddMesh(tyre, rubber, name: "tyre");
                    node.Position = new Vector3(position.X, ground.Height + 0.22f + (layer * 0.42f), position.Z);
                    node.EulerAngles = new Vector3(MathF.PI / 2f, 0f, 0f);
                }
            }
        }

        _ = concrete;
    }

    /// <summary>Trees (with LOD and foliage translucency/SSS), rocks, hay bales,
    /// translucent Blender feather flags and floodlight towers.</summary>
    private void BuildScenery(ModelLibrary models, Material concrete)
    {
        Geometry trunk = _scene.CreateCylinderGeometry(0.16f, 0.26f, 3.2f, 7);
        Geometry canopy = _scene.CreateConeGeometry(1.7f, 4.4f, 9);
        Geometry rock = _scene.CreateSphereGeometry(1f, 9, 6);
        Geometry bale = _scene.CreateCylinderGeometry(0.6f, 0.6f, 1.2f, 10);

        Material bark = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.18f, 0.12f, 0.08f, 1f), 0f, 0.95f));
        Material leaves = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.08f, 0.24f, 0.07f, 1f), 0f, 0.82f) with
        {
            Translucency = 0.55f,
            TranslucencyColor = new Vector3(0.45f, 0.85f, 0.18f),
            Subsurface = 0.35f,
            SubsurfaceColor = new Vector3(0.35f, 0.75f, 0.12f),
        });
        Material stone = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.24f, 0.23f, 0.22f, 1f), 0f, 0.9f));
        Material straw = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.52f, 0.42f, 0.15f, 1f), 0f, 0.95f));

        bool pineStyled = false;
        bool oakStyled = false;

        int placed = 0;
        for (int attempt = 0; attempt < 2000 && placed < 190; attempt++)
        {
            float x = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.95f;
            float z = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.95f;
            GroundSample ground = _terrain.Sample(x, z);
            if (ground.Distance < Track.HalfWidth + 7f || (ground.Distance > 70f && _random.NextDouble() > 0.35))
            {
                continue;
            }

            placed++;
            bool pine = _random.NextDouble() > 0.4;
            float height = pine ? 9f + ((float)_random.NextDouble() * 7f) : 7f + ((float)_random.NextDouble() * 5f);
            float yaw = (float)_random.NextDouble() * MathF.Tau;
            Vector3 position = new(x, ground.Height - 0.15f, z);
            if (models.Place(pine ? "pine-tree" : "oak-tree", null, position, yaw, height, fitHeight: true) is { } placedTree)
            {
                if (ground.Distance > 35f)
                {
                    placedTree.SetShadowsRecursive(cast: false, receive: true);
                }

                // Apply thin-leaf translucency + subsurface scattering once on the shared prototype materials.
                if ((pine && !pineStyled) || (!pine && !oakStyled))
                {
                    ApplyMaterialRecursive(placedTree, null, o => o with
                    {
                        Translucency = 0.42f,
                        TranslucencyColor = new Vector3(0.5f, 0.85f, 0.25f),
                        Subsurface = 0.25f,
                        SubsurfaceColor = new Vector3(0.4f, 0.72f, 0.18f),
                    });
                    if (pine)
                    {
                        pineStyled = true;
                    }
                    else
                    {
                        oakStyled = true;
                    }
                }

                continue;
            }

            Node tree = _scene.CreateNode(null, "tree");
            tree.Position = position;
            tree.Scale = new Vector3(height / 6.6f);
            Node stem = _scene.AddMesh(trunk, bark, tree, "trunk");
            stem.Position = new Vector3(0f, 1.6f, 0f);
            Node crown = _scene.AddMesh(canopy, leaves, tree, "canopy");
            crown.Position = new Vector3(0f, 4.4f, 0f);
        }

        for (int i = 0; i < 90; i++)
        {
            float x = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.9f;
            float z = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.9f;
            GroundSample ground = _terrain.Sample(x, z);
            if (ground.Distance < Track.HalfWidth + 3f)
            {
                continue;
            }

            float size = 0.8f + ((float)_random.NextDouble() * 2.4f);
            float yaw = (float)_random.NextDouble() * MathF.Tau;
            Vector3 position = new(x, ground.Height - (size * 0.12f), z);
            if (models.Place("boulder", null, position, yaw, size) is not null)
            {
                continue;
            }

            Node node = _scene.AddMesh(rock, stone, name: "rock");
            node.Position = position;
            node.Scale = new Vector3(size * 0.5f, size * 0.3f, size * 0.5f);
            node.EulerAngles = new Vector3(0f, yaw, 0f);
        }

        foreach (TrackFeature feature in _track.Features)
        {
            float distance = feature.Start - 6f;
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            for (int i = 0; i < 4; i++)
            {
                Vector3 position = centre + (right * (Track.HalfWidth + 1.8f)) + (tangent * ((i - 1.5f) * 1.25f));
                GroundSample ground = _terrain.Sample(position.X, position.Z);
                models.Place("tire-stack", null, new Vector3(position.X, ground.Height, position.Z), i * 0.9f, 1.15f);
            }
        }

        foreach (TrackFeature feature in _track.Features)
        {
            for (int i = 0; i < 6; i++)
            {
                float distance = feature.Start + (feature.Length * 0.5f) + ((i - 3) * 1.6f);
                Vector3 centre = _track.PositionAt(distance);
                Vector3 tangent = _track.TangentAt(distance);
                Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
                Vector3 position = centre + (right * (i % 2 == 0 ? 1f : -1f) * (Track.HalfWidth + 3.4f));
                GroundSample ground = _terrain.Sample(position.X, position.Z);
                Node node = _scene.AddMesh(bale, straw, name: "bale");
                node.Position = new Vector3(position.X, ground.Height + 0.6f, position.Z);
                node.EulerAngles = new Vector3(MathF.PI / 2f, MathF.Atan2(tangent.X, tangent.Z), 0f);
            }
        }

        BuildFloodlights(concrete);
        BuildMarkerFlags(models);
    }

    private void BuildFloodlights(Material concrete)
    {
        Geometry mast = _scene.CreateCylinderGeometry(0.12f, 0.2f, 12f, 8);
        Geometry head = _scene.CreateBoxGeometry(2.2f, 0.9f, 0.5f);
        Material metal = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.42f, 0.44f, 0.47f, 1f), 0.85f, 0.35f));
        Material lampMaterial = _scene.CreateMaterial(MaterialOptions.Basic(new Vector4(1f, 0.95f, 0.85f, 1f)) with
        {
            Emissive = new Vector3(1f, 0.93f, 0.78f),
            EmissiveIntensity = 6f,
        });

        for (int i = 0; i < 6; i++)
        {
            float distance = _track.Length * i / 6f;
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            Vector3 position = centre + (right * (Track.HalfWidth + 7f));
            GroundSample ground = _terrain.Sample(position.X, position.Z);

            Node tower = _scene.CreateNode(null, "floodlight");
            tower.Position = new Vector3(position.X, ground.Height, position.Z);
            Node pole = _scene.AddMesh(mast, metal, tower, "mast");
            pole.Position = new Vector3(0f, 6f, 0f);
            Node box = _scene.AddMesh(head, lampMaterial, tower, "head");
            box.Position = new Vector3(0f, 12f, 0f);
            box.LookAt(new Vector3(centre.X, ground.Height + 1f, centre.Z));

            Node lamp = _scene.AddLight(
                Light.Spot(new Vector3(1f, 0.94f, 0.82f), 900f, range: 60f, innerAngle: 0.35f, outerAngle: 0.62f) with
                {
                    CastShadow = i % 2 == 0,
                    Enabled = false,
                    ShadowNormalBias = 2f,
                },
                tower,
                "floodlight-lamp");
            lamp.Position = new Vector3(0f, 12f, 0f);
            lamp.LookAt(new Vector3(centre.X, ground.Height, centre.Z));
            NightLights.Add(lamp);
        }

        _ = concrete;
    }

    /// <summary>Blender curved feather flags with translucent sun-lit fabric.</summary>
    private void BuildMarkerFlags(ModelLibrary models)
    {
        Texture checker = ProceduralTextures.Checker(_scene, new Vector3(0.9f, 0.9f, 0.9f), new Vector3(0.05f, 0.05f, 0.05f), 4);
        Material flagMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.72f) with
        {
            BaseColorMap = checker,
            CullMode = CullMode.None,
            Translucency = 0.75f,
            TranslucencyColor = new Vector3(0.95f, 0.9f, 0.75f),
        });
        Geometry cloth = _scene.CreatePlaneGeometry(1.1f, 0.7f);
        Geometry pole = _scene.CreateCylinderGeometry(0.03f, 0.03f, 2.2f, 6);
        Material poleMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.8f, 0.8f, 0.82f, 1f), 0.6f, 0.4f));

        bool flagStyled = false;
        for (int i = 0; i < 26; i++)
        {
            float distance = _track.Length * i / 26f;
            Vector3 centre = _track.PositionAt(distance);
            Vector3 tangent = _track.TangentAt(distance);
            Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
            int side = i % 2 == 0 ? 1 : -1;
            Vector3 position = centre + (right * side * (Track.HalfWidth + 2.8f));
            GroundSample ground = _terrain.Sample(position.X, position.Z);
            float yaw = MathF.Atan2(tangent.X, tangent.Z) + (side > 0 ? 0.35f : MathF.PI - 0.35f);

            if (models.Place("feather-flag", null, new Vector3(position.X, ground.Height, position.Z), yaw, 3.8f, fitHeight: true) is { } feather)
            {
                if (!flagStyled)
                {
                    ApplyMaterialRecursive(feather, "feather_sail", o => o with
                    {
                        CullMode = CullMode.None,
                        Translucency = 0.82f,
                        TranslucencyColor = new Vector3(0.35f, 0.88f, 1f),
                        Subsurface = 0.35f,
                        SubsurfaceColor = new Vector3(0.25f, 0.82f, 1f),
                    });
                    flagStyled = true;
                }

                Flags.Add(feather);
                continue;
            }

            Node group = _scene.CreateNode(null, "flag");
            group.Position = new Vector3(position.X, ground.Height, position.Z);
            group.EulerAngles = new Vector3(0f, MathF.Atan2(tangent.X, tangent.Z), 0f);
            Node stick = _scene.AddMesh(pole, poleMaterial, group, "pole");
            stick.Position = new Vector3(0f, 1.1f, 0f);
            Node banner = _scene.AddMesh(cloth, flagMaterial, group, "cloth");
            banner.Position = new Vector3(0.55f, 1.8f, 0f);
            banner.EulerAngles = new Vector3(0f, MathF.PI / 2f, 0f);
            Flags.Add(banner);
        }
    }

    /// <summary>Blender steel-truss start/finish gantry arch with glowing start lights
    /// and a checkered start line.</summary>
    private void BuildStartGate(ModelLibrary models, Material concrete)
    {
        Vector3 centre = _track.PositionAt(0f);
        Vector3 tangent = _track.TangentAt(0f);
        float heading = MathF.Atan2(tangent.X, tangent.Z);
        GroundSample ground = _terrain.Sample(centre.X, centre.Z);

        Texture checker = ProceduralTextures.Checker(_scene, new Vector3(0.95f, 0.95f, 0.95f), new Vector3(0.04f, 0.04f, 0.04f), 10);
        Material lineMaterial = _scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.75f) with
        {
            BaseColorMap = checker,
            CullMode = CullMode.None,
            UvScale = new Vector2(3f, 1f),
        });

        Node gate = _scene.CreateNode(null, "start-gate");
        gate.Position = new Vector3(centre.X, ground.Height, centre.Z);
        gate.EulerAngles = new Vector3(0f, heading, 0f);

        Node line = _scene.AddMesh(_scene.CreatePlaneGeometry(Track.HalfWidth * 2f, 1.2f), lineMaterial, gate, "finish-line");
        line.Position = new Vector3(0f, 0.08f, 0f);
        line.EulerAngles = new Vector3(-MathF.PI / 2f, 0f, 0f);
        line.CastShadow = false;

        // Place our Blender-authored steel-truss start arch right over the finish line.
        float archSpan = (Track.HalfWidth + 1.8f) * 2f;
        if (models.Place("start-arch", gate, Vector3.Zero, 0f, archSpan) is not null)
        {
            return;
        }

        // Fallback primitives if start-arch.glb is missing.
        Geometry pillar = _scene.CreateBoxGeometry(0.7f, 6.5f, 0.7f);
        for (int side = -1; side <= 1; side += 2)
        {
            Node column = _scene.AddMesh(pillar, concrete, gate, "gate-pillar");
            column.Position = new Vector3(side * (Track.HalfWidth + 1.4f), 3.25f, 0f);
        }

        Node banner = _scene.AddMesh(_scene.CreatePlaneGeometry((Track.HalfWidth + 1.4f) * 2f, 1.6f), lineMaterial, gate, "gate-banner");
        banner.Position = new Vector3(0f, 6f, 0f);
    }

    /// <summary>Trackside paddock: Blender translucent canopy tents + a concrete
    /// pit wall whose lighting is baked into a real lightmap.</summary>
    private void BuildPaddockArea(ModelLibrary models, Material concrete)
    {
        Vector3 start = _track.PositionAt(6f);
        Vector3 tangent = _track.TangentAt(6f);
        Vector3 right = Vector3.Normalize(new Vector3(tangent.Z, 0f, -tangent.X));
        float heading = MathF.Atan2(tangent.X, tangent.Z);

        // Place 3 Blender pit canopy tents along the right-hand paddock with translucent fabric roofs.
        bool tentStyled = false;
        for (int i = 0; i < 3; i++)
        {
            Vector3 pos = start + (right * (Track.HalfWidth + 7.5f)) + (tangent * ((i - 1) * 6.5f));
            GroundSample ground = _terrain.Sample(pos.X, pos.Z);
            if (models.Place("pit-tent", null, new Vector3(pos.X, ground.Height, pos.Z), heading, 4.4f) is { } tent)
            {
                if (!tentStyled)
                {
                    ApplyMaterialRecursive(tent, "tent_roof", o => o with
                    {
                        CullMode = CullMode.None,
                        Translucency = 0.78f,
                        TranslucencyColor = new Vector3(1f, 0.52f, 0.16f),
                        Subsurface = 0.35f,
                        SubsurfaceColor = new Vector3(1f, 0.45f, 0.12f),
                    });
                    tentStyled = true;
                }
            }
        }

        // Concrete pit wall opposite the paddock tents — receives a CPU raytraced lightmap!
        Vector3 wallPos = start - (right * (Track.HalfWidth + 4.8f));
        GroundSample wallGround = _terrain.Sample(wallPos.X, wallPos.Z);
        Material wallMat = _scene.CreateMaterial(concrete.Options with
        {
            BaseColor = new Vector4(0.88f, 0.87f, 0.84f, 1f),
            LightmapIntensity = 1.25f,
        });
        Node wall = _scene.AddMesh(_scene.CreateBoxGeometry(0.6f, 1.8f, 14f), wallMat, name: "paddock-pit-wall");
        wall.Position = new Vector3(wallPos.X, wallGround.Height + 0.9f, wallPos.Z);
        wall.EulerAngles = new Vector3(0f, heading, 0f);
        PaddockWallNode = wall;
        PaddockWallMaterial = wallMat;
    }

    /// <summary>Places a local box-projected reflection probe over the start/finish arena.</summary>
    private void BuildReflectionProbe()
    {
        Vector3 start = _track.PositionAt(4f);
        GroundSample ground = _terrain.Sample(start.X, start.Z);
        StartReflectionProbe = _scene.AddReflectionProbe(
            ReflectionProbe.Default with
            {
                BoxExtents = new Vector3(36f, 18f, 36f),
                Intensity = 1.15f,
                BlendDistance = 4f,
                BoxProjection = true,
            },
            new Vector3(start.X, ground.Height + 3.2f, start.Z),
            name: "start-reflection-probe");
    }

    private static void ApplyMaterialRecursive(
        Node root,
        string? nameContains,
        Func<MaterialOptions, MaterialOptions> update)
    {
        HashSet<uint> visited = [];
        Stack<Node> stack = new();
        stack.Push(root);
        while (stack.TryPop(out Node? node))
        {
            if ((nameContains is null || node.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase))
                && node.Material is { } mat
                && visited.Add(mat.Id))
            {
                mat.Update(update);
            }

            foreach (Node child in node.Children)
            {
                stack.Push(child);
            }
        }
    }
}
