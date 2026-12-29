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

    /// <summary>Calm trackside mirror pond node carrying the real-time planar reflector.</summary>
    public Node? MirrorPondNode { get; private set; }

    /// <summary>Total number of GPU-instanced procedural foliage, rock and tree copies placed.</summary>
    public int ProceduralInstanceCount { get; private set; }

    /// <summary>Number of spatial chunk draw nodes holding all procedural instances.</summary>
    public int ProceduralChunkCount { get; private set; }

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
        BuildMirrorPond();
        BuildWetPuddles();
        BuildTrackDecals();
        BuildTrackEdges(concreteMaterial);
        BuildScenery(models, concreteMaterial);
        BuildProceduralNature(concreteMaterial);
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

    /// <summary>
    /// Calm trackside mirror pond showcasing real-time Planar Reflections:
    /// re-renders the scene from the mirrored camera so off-screen tree crowns,
    /// clouds, the Blender start arch and pit wall reflect vividly in the water.
    /// </summary>
    private void BuildMirrorPond()
    {
        // Subtle organic calm-water ripple normal map so reflections shimmer naturally.
        Texture rippleNormal = CreateWaterRippleNormal(_scene);
        Material waterMat = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.025f, 0.055f, 0.070f, 1f), 0.32f, 0.025f) with
        {
            NormalMap = rippleNormal,
            NormalScale = 0.035f,
            UvScale = new Vector2(5f, 4f),
            Clearcoat = 1f,
            ClearcoatRoughness = 0.015f,
            Reflectance = 0.95f,
        });

        // Build an elliptical XZ disc whose rim extends smoothly into the sloped pond banks.
        const int segments = 40;
        const int rings = 4;
        float rx = _terrain.PondRadiusAlong * 1.18f;
        float rz = _terrain.PondRadiusAcross * 1.18f;
        MeshBuilder builder = new();
        builder.Add(Vector3.Zero, Vector3.UnitY, new Vector2(0.5f, 0.5f));
        for (int r = 1; r <= rings; r++)
        {
            float frac = r / (float)rings;
            for (int s = 0; s < segments; s++)
            {
                float a = s * (MathF.Tau / segments);
                float x = MathF.Cos(a) * rx * frac;
                float z = MathF.Sin(a) * rz * frac;
                builder.Add(
                    new Vector3(x, 0f, z),
                    Vector3.UnitY,
                    new Vector2(0.5f + (MathF.Cos(a) * 0.5f * frac), 0.5f + (MathF.Sin(a) * 0.5f * frac)));
            }
        }

        for (int s = 0; s < segments; s++)
        {
            uint next = (uint)((s + 1) % segments);
            builder.Triangle(0, 1 + next, 1 + (uint)s);
        }

        for (int r = 1; r < rings; r++)
        {
            uint innerStart = 1 + (uint)((r - 1) * segments);
            uint outerStart = 1 + (uint)(r * segments);
            for (int s = 0; s < segments; s++)
            {
                uint next = (uint)((s + 1) % segments);
                builder.Quad(innerStart + (uint)s, innerStart + next, outerStart + next, outerStart + (uint)s);
            }
        }

        Geometry pondGeo = builder.Build(_scene, computeNormals: false);
        Node pond = _scene.AddMesh(pondGeo, waterMat, name: "mirror-pond");
        float yaw = MathF.Atan2(-_terrain.PondAxisAlong.Y, _terrain.PondAxisAlong.X);
        pond.Position = new Vector3(_terrain.PondCenter.X, _terrain.PondWaterLevel, _terrain.PondCenter.Y);
        pond.EulerAngles = new Vector3(0f, yaw, 0f);
        pond.CastShadow = false;
        pond.ReceiveShadow = true;
        pond.PlanarReflection = PlanarReflection.Horizontal(
            intensity: 1.08f,
            resolutionScale: 0.65f,
            distortion: 0.008f) with
        {
            ClipBias = 0.03f,
            MaxRoughness = 0.30f,
            PlaneTolerance = 0.30f,
        };
        MirrorPondNode = pond;
    }

    private static Texture CreateWaterRippleNormal(Scene scene)
    {
        const int sz = 128;
        byte[] height = new byte[sz * sz * 4];
        // Periodic multi-frequency organic ripples (no visible diagonal stripes).
        (float Fx, float Fy, float Amp, float Phase)[] waves =
        [
            (2f, 1f, 0.22f, 0.3f),
            (-1f, 3f, 0.20f, 1.7f),
            (3f, -2f, 0.16f, 2.9f),
            (5f, 4f, 0.11f, 0.8f),
            (-4f, 6f, 0.09f, 4.1f),
            (7f, -5f, 0.06f, 2.2f),
            (-8f, -7f, 0.04f, 5.4f),
        ];
        for (int y = 0; y < sz; y++)
        {
            float v = y / (float)sz * MathF.Tau;
            for (int x = 0; x < sz; x++)
            {
                float u = x / (float)sz * MathF.Tau;
                float h = 0f;
                for (int w = 0; w < waves.Length; w++)
                {
                    h += MathF.Sin((u * waves[w].Fx) + (v * waves[w].Fy) + waves[w].Phase) * waves[w].Amp;
                }

                byte b = (byte)Math.Clamp((int)((h * 0.5f + 0.5f) * 255f), 0, 255);
                int p = ((y * sz) + x) * 4;
                height[p] = b;
                height[p + 1] = b;
                height[p + 2] = b;
                height[p + 3] = 255;
            }
        }

        byte[] normalBytes = TextureTools.HeightToNormal(height, sz, sz, strength: 0.9f);
        Texture tex = scene.CreateTexture(sz, sz, normalBytes, TextureFormat.Rgba8Unorm);
        tex.SetSampler(WrapMode.Repeat, WrapMode.Repeat, linearFilter: true, mipmaps: true, anisotropy: 4);
        return tex;
    }

    /// <summary>
    /// Procedural Instancing showcase: scatters thousands of algorithmically varied
    /// grass tufts, wildflowers, trackside stones and outer valley pines into spatial
    /// frustum-culled GPU instanced chunks (only ~40 draw calls for 7,000+ copies).
    /// </summary>
    private void BuildProceduralNature(Material concreteMaterial)
    {
        const float extent = (TerrainField.WorldSize * 0.5f) - 8f;
        Vector2 areaMin = new(-extent, -extent);
        Vector2 areaMax = new(extent, extent);
        Node root = _scene.CreateNode(null, "procedural-nature");
        int totalInstances = 0;
        int totalChunks = 0;

        // 1. 4,800 clustered grass tufts blanketing the hillsides and pond shoreline (never on dirt track or inside pond).
        Geometry grassTuftGeo = BuildGrassTuftGeometry(_scene);
        Material grassTuftMat = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.18f, 0.34f, 0.09f, 1f), 0f, 0.78f) with
        {
            CullMode = CullMode.None,
            Translucency = 0.65f,
            TranslucencyColor = new Vector3(0.55f, 0.88f, 0.20f),
            Subsurface = 0.30f,
            SubsurfaceColor = new Vector3(0.42f, 0.76f, 0.15f),
        });
        IReadOnlyList<Node> grassChunks = _scene.AddProceduralInstances(
            grassTuftGeo,
            grassTuftMat,
            ProceduralScatterOptions.Default with
            {
                Seed = 20261,
                Count = 4800,
                AreaMin = areaMin,
                AreaMax = areaMax,
                Distribution = ScatterDistribution.Clustered,
                ClusterScale = 0.045f,
                ClusterThreshold = 0.22f,
                ScaleMin = 0.65f,
                ScaleMax = 1.65f,
                VerticalScaleVariance = 0.38f,
                TiltMax = 0.24f,
                AlignToNormal = 0.65f,
                MaxSlopeAngle = 0.82f,
                VerticalOffset = -0.04f,
                ChunkGridX = 6,
                ChunkGridZ = 6,
            },
            (x, z) =>
            {
                GroundSample g = _terrain.Sample(x, z);
                float pondDist = _terrain.PondNormalizedDistance(x, z);
                if (g.Distance < Track.HalfWidth + Track.ShoulderWidth - 0.15f || pondDist < 1.05f)
                {
                    return new ScatterSurface(g.Height, Vector3.UnitY, 0f);
                }

                // Lush extra density right along the pond banks and track berm edges.
                float shoreBoost = pondDist < 1.55f ? 1f : 0.85f;
                return new ScatterSurface(g.Height, _terrain.NormalAt(x, z), shoreBoost);
            },
            parent: root,
            namePrefix: "proc-grass",
            castShadow: false,
            receiveShadow: true);
        totalChunks += grassChunks.Count;
        totalInstances += grassChunks.Sum(c => c.InstanceCount);

        // 2. 950 warm golden meadow wildflower / tall dry scrub tufts for colour variation across the meadow.
        Geometry scrubGeo = BuildGrassTuftGeometry(_scene, tall: true);
        Material scrubMat = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.58f, 0.44f, 0.14f, 1f), 0f, 0.82f) with
        {
            CullMode = CullMode.None,
            Translucency = 0.60f,
            TranslucencyColor = new Vector3(0.95f, 0.72f, 0.22f),
            Subsurface = 0.25f,
            SubsurfaceColor = new Vector3(0.85f, 0.60f, 0.18f),
        });
        IReadOnlyList<Node> scrubChunks = _scene.AddProceduralInstances(
            scrubGeo,
            scrubMat,
            ProceduralScatterOptions.Default with
            {
                Seed = 20262,
                Count = 950,
                AreaMin = areaMin,
                AreaMax = areaMax,
                Distribution = ScatterDistribution.Clustered,
                ClusterScale = 0.055f,
                ClusterThreshold = 0.34f,
                ScaleMin = 0.75f,
                ScaleMax = 1.55f,
                VerticalScaleVariance = 0.35f,
                TiltMax = 0.20f,
                AlignToNormal = 0.55f,
                MaxSlopeAngle = 0.78f,
                VerticalOffset = -0.05f,
                ChunkGridX = 6,
                ChunkGridZ = 6,
            },
            (x, z) =>
            {
                GroundSample g = _terrain.Sample(x, z);
                float pondDist = _terrain.PondNormalizedDistance(x, z);
                if (g.Distance < Track.HalfWidth + Track.ShoulderWidth + 0.3f || pondDist < 1.04f)
                {
                    return new ScatterSurface(g.Height, Vector3.UnitY, 0f);
                }

                return new ScatterSurface(g.Height, _terrain.NormalAt(x, z), pondDist < 1.45f ? 1f : 0.7f);
            },
            parent: root,
            namePrefix: "proc-scrub",
            castShadow: false,
            receiveShadow: true);
        totalChunks += scrubChunks.Count;
        totalInstances += scrubChunks.Sum(c => c.InstanceCount);

        // 3. 1,100 Poisson-disk spaced pebbles & field stones along track shoulders and pond shore.
        Geometry pebbleGeo = BuildFacetedRockGeometry(_scene);
        Material pebbleMat = _scene.CreateMaterial(concreteMaterial.Options with
        {
            BaseColor = new Vector4(0.42f, 0.39f, 0.36f, 1f),
            Roughness = 0.90f,
        });
        IReadOnlyList<Node> rockChunks = _scene.AddProceduralInstances(
            pebbleGeo,
            pebbleMat,
            ProceduralScatterOptions.Default with
            {
                Seed = 20263,
                Count = 1100,
                AreaMin = areaMin,
                AreaMax = areaMax,
                Distribution = ScatterDistribution.PoissonDisk,
                MinSpacing = 2.1f,
                ScaleMin = 0.22f,
                ScaleMax = 0.78f,
                VerticalScaleVariance = 0.42f,
                TiltMax = 0.45f,
                AlignToNormal = 0.75f,
                MaxSlopeAngle = 0.95f,
                VerticalOffset = -0.08f,
                ChunkGridX = 6,
                ChunkGridZ = 6,
            },
            (x, z) =>
            {
                GroundSample g = _terrain.Sample(x, z);
                float pondDist = _terrain.PondNormalizedDistance(x, z);
                if (g.Distance < Track.HalfWidth + 1.8f || pondDist < 0.92f)
                {
                    return new ScatterSurface(g.Height, Vector3.UnitY, 0f);
                }

                // Concentrate rocks along the pond rim and track shoulders, sparser far out.
                float density = pondDist < 1.38f
                    ? 1f
                    : g.Distance < Track.HalfWidth + 6.5f ? 0.65f : 0.28f;
                return new ScatterSurface(g.Height, _terrain.NormalAt(x, z), density);
            },
            parent: root,
            namePrefix: "proc-rocks",
            castShadow: true,
            receiveShadow: true);
        totalChunks += rockChunks.Count;
        totalInstances += rockChunks.Sum(c => c.InstanceCount);

        // 4. 420 Poisson-disk spaced procedural pine trees across the outer valley hills (with real instanced shadows).
        Geometry pineGeo = BuildStylizedPineGeometry(_scene);
        Material pineMat = _scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.045f, 0.135f, 0.050f, 1f), 0f, 0.88f) with
        {
            Translucency = 0.38f,
            TranslucencyColor = new Vector3(0.32f, 0.65f, 0.18f),
            Subsurface = 0.20f,
            SubsurfaceColor = new Vector3(0.24f, 0.52f, 0.14f),
        });
        IReadOnlyList<Node> pineChunks = _scene.AddProceduralInstances(
            pineGeo,
            pineMat,
            ProceduralScatterOptions.Default with
            {
                Seed = 20264,
                Count = 420,
                AreaMin = areaMin,
                AreaMax = areaMax,
                Distribution = ScatterDistribution.PoissonDisk,
                MinSpacing = 5.8f,
                ScaleMin = 0.75f,
                ScaleMax = 1.65f,
                VerticalScaleVariance = 0.28f,
                TiltMax = 0.06f,
                AlignToNormal = 0.12f,
                MaxSlopeAngle = 0.70f,
                VerticalOffset = -0.18f,
                ChunkGridX = 4,
                ChunkGridZ = 4,
            },
            (x, z) =>
            {
                GroundSample g = _terrain.Sample(x, z);
                float pondDist = _terrain.PondNormalizedDistance(x, z);
                if (g.Distance < Track.HalfWidth + 24f || pondDist < 1.85f)
                {
                    return new ScatterSurface(g.Height, Vector3.UnitY, 0f);
                }

                return new ScatterSurface(g.Height, _terrain.NormalAt(x, z), 0.85f);
            },
            parent: root,
            namePrefix: "proc-pines",
            castShadow: true,
            receiveShadow: true);
        totalChunks += pineChunks.Count;
        totalInstances += pineChunks.Sum(c => c.InstanceCount);

        ProceduralInstanceCount = totalInstances;
        ProceduralChunkCount = totalChunks;
    }

    /// <summary>Builds a lush 7-blade radiating arched 3D grass clump (21 triangles).</summary>
    private static Geometry BuildGrassTuftGeometry(Scene scene, bool tall = false)
    {
        MeshBuilder mb = new();
        const int blades = 7;
        float baseH = tall ? 0.68f : 0.40f;
        float baseW = tall ? 0.042f : 0.052f;
        for (int b = 0; b < blades; b++)
        {
            float a = (b * (MathF.Tau / blades)) + (b * 0.17f);
            Vector3 radial = new(MathF.Cos(a), 0f, MathF.Sin(a));
            Vector3 side = new(-radial.Z, 0f, radial.X);
            float h = baseH * (0.72f + (0.45f * ((b * 37 % 10) / 9f)));
            float spread = (tall ? 0.16f : 0.12f) * (0.7f + (0.5f * (b % 3) / 2f));
            Vector3 root = radial * (tall ? 0.04f : 0.06f);
            Vector3 midPos = root + (radial * (spread * 0.45f)) + new Vector3(0f, h * 0.56f, 0f);
            Vector3 tipPos = root + (radial * spread) + new Vector3(0f, h, 0f);
            Vector3 bladeNormal = Vector3.Normalize(Vector3.UnitY + (radial * 0.35f));

            uint v0 = mb.Add(root - (side * baseW), bladeNormal, new Vector2(0f, 0f));
            uint v1 = mb.Add(root + (side * baseW), bladeNormal, new Vector2(1f, 0f));
            uint v2 = mb.Add(midPos - (side * (baseW * 0.55f)), bladeNormal, new Vector2(0.15f, 0.55f));
            uint v3 = mb.Add(midPos + (side * (baseW * 0.55f)), bladeNormal, new Vector2(0.85f, 0.55f));
            uint tip = mb.Add(tipPos, bladeNormal, new Vector2(0.5f, 1f));

            mb.Quad(v0, v1, v3, v2);
            mb.Triangle(v2, v3, tip);
        }

        return mb.Build(scene, computeNormals: false);
    }

    /// <summary>Builds an organically deformed faceted rock for instanced trackside stones.</summary>
    private static Geometry BuildFacetedRockGeometry(Scene scene)
    {
        const int rings = 4;
        const int segs = 7;
        MeshBuilder mb = new();
        for (int r = 0; r <= rings; r++)
        {
            float v = r / (float)rings;
            float phi = v * MathF.PI;
            float sinPhi = MathF.Sin(phi);
            float cosPhi = MathF.Cos(phi);
            for (int s = 0; s <= segs; s++)
            {
                float u = s / (float)segs;
                float theta = u * MathF.Tau;
                float wobble = 0.78f + (0.28f * MathF.Sin((theta * 2f) + (phi * 3f))) + (0.14f * MathF.Cos(theta * 3f));
                Vector3 p = new(
                    MathF.Cos(theta) * sinPhi * wobble,
                    ((cosPhi * 0.62f) + 0.35f) * wobble,
                    MathF.Sin(theta) * sinPhi * wobble);
                mb.Add(p, Vector3.Normalize(p), new Vector2(u, v));
            }
        }

        int stride = segs + 1;
        for (int r = 0; r < rings; r++)
        {
            for (int s = 0; s < segs; s++)
            {
                uint a = (uint)((r * stride) + s);
                uint b = a + 1;
                uint c = a + (uint)stride + 1;
                uint d = a + (uint)stride;
                mb.Quad(a, d, c, b);
            }
        }

        return mb.Build(scene, computeNormals: true);
    }

    /// <summary>Builds a 3-tier alpine pine silhouette for efficient GPU instancing.</summary>
    private static Geometry BuildStylizedPineGeometry(Scene scene)
    {
        const int sides = 7;
        MeshBuilder mb = new();
        (float Y0, float Y1, float R)[] tiers =
        [
            (1.2f, 4.4f, 1.9f),
            (3.1f, 6.4f, 1.45f),
            (5.0f, 8.2f, 0.95f),
        ];

        foreach ((float y0, float y1, float r) in tiers)
        {
            uint apex = mb.Add(new Vector3(0f, y1, 0f), Vector3.UnitY, new Vector2(0.5f, 1f));
            uint ringStart = (uint)mb.VertexCount;
            for (int i = 0; i < sides; i++)
            {
                float a = i * (MathF.Tau / sides);
                float ca = MathF.Cos(a);
                float sa = MathF.Sin(a);
                mb.Add(
                    new Vector3(ca * r, y0, sa * r),
                    Vector3.Normalize(new Vector3(ca, 0.45f, sa)),
                    new Vector2(i / (float)sides, 0f));
            }

            for (int i = 0; i < sides; i++)
            {
                uint cur = ringStart + (uint)i;
                uint next = ringStart + (uint)((i + 1) % sides);
                mb.Triangle(cur, next, apex);
            }
        }

        return mb.Build(scene, computeNormals: true);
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

        // Keep hero Rodin trees clear of the track and mirror pond basin.
        int placed = 0;
        for (int attempt = 0; attempt < 2000 && placed < 190; attempt++)
        {
            float x = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.95f;
            float z = ((float)_random.NextDouble() - 0.5f) * TerrainField.WorldSize * 0.95f;
            GroundSample ground = _terrain.Sample(x, z);
            if (ground.Distance < Track.HalfWidth + 7f
                || _terrain.PondNormalizedDistance(x, z) < 1.25f
                || (ground.Distance > 70f && _random.NextDouble() > 0.35))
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
            if (ground.Distance < Track.HalfWidth + 3f || _terrain.PondNormalizedDistance(x, z) < 1.05f)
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

        // Concrete pit wall framed just past the mirror pond — receives a CPU raytraced lightmap
        // AND reflects cleanly in the calm pond water!
        Vector3 wallPos = start - (right * (Track.HalfWidth + 17.5f)) + (tangent * 2f);
        GroundSample wallGround = _terrain.Sample(wallPos.X, wallPos.Z);
        Material wallMat = _scene.CreateMaterial(concrete.Options with
        {
            BaseColor = new Vector4(0.88f, 0.87f, 0.84f, 1f),
            LightmapIntensity = 1.25f,
        });
        Node wall = _scene.AddMesh(_scene.CreateBoxGeometry(0.6f, 2.2f, 14f), wallMat, name: "paddock-pit-wall");
        wall.Position = new Vector3(wallPos.X, wallGround.Height + 1.1f, wallPos.Z);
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
