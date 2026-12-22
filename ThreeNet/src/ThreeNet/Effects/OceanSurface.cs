using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet.Effects;

/// <summary>How a large body of water looks: sea, river, swamp or canal.</summary>
public readonly record struct OpenWaterStyle
{
    /// <summary>Water you cannot see the bottom of.</summary>
    public Vector3 DeepColor { get; init; }

    /// <summary>Thin or shallow water, and the light that comes through a crest.</summary>
    public Vector3 ShallowColor { get; init; }

    /// <summary>0 is mud, 1 is a coral lagoon.</summary>
    public float Clarity { get; init; }

    /// <summary>How readily the water whitens.</summary>
    public float Foam { get; init; }

    /// <summary>Ripples too small for the mesh.</summary>
    public float Ripples { get; init; }

    /// <summary>Colour of whatever floats on top; only a <see cref="FlowSurface"/> draws it.</summary>
    public Vector3 FilmColor { get; init; }

    /// <summary>How much of that film there is.</summary>
    public float Film { get; init; }

    /// <summary>Blue over a reef.</summary>
    public static OpenWaterStyle TropicalSea => new()
    {
        DeepColor = new Vector3(0.004f, 0.055f, 0.105f),
        ShallowColor = new Vector3(0.045f, 0.42f, 0.44f),
        Clarity = 0.9f,
        Foam = 0.9f,
        Ripples = 1f,
    };

    /// <summary>Green mountain water.</summary>
    public static OpenWaterStyle MountainRiver => new()
    {
        DeepColor = new Vector3(0.012f, 0.075f, 0.062f),
        ShallowColor = new Vector3(0.10f, 0.33f, 0.27f),
        Clarity = 0.75f,
        Foam = 1f,
        Ripples = 1f,
    };

    /// <summary>A river carrying its own banks downstream.</summary>
    public static OpenWaterStyle MuddyRiver => new()
    {
        DeepColor = new Vector3(0.105f, 0.066f, 0.034f),
        ShallowColor = new Vector3(0.27f, 0.185f, 0.105f),
        Clarity = 0.12f,
        Foam = 0.85f,
        Ripples = 0.9f,
    };

    /// <summary>Peat water, nearly black.</summary>
    public static OpenWaterStyle BlackWater => new()
    {
        DeepColor = new Vector3(0.010f, 0.012f, 0.007f),
        ShallowColor = new Vector3(0.060f, 0.058f, 0.026f),
        Clarity = 0.3f,
        Foam = 0.35f,
        Ripples = 0.45f,
        FilmColor = new Vector3(0.09f, 0.14f, 0.035f),
        Film = 0.55f,
    };
}

/// <summary>
/// What lies under the water: a floor that slopes, sand with patches of reef or stone. Water shows it as far as its
/// <see cref="OpenWaterStyle.Clarity"/> lets it, red fading first.
/// </summary>
public readonly record struct WaterFloor
{
    /// <summary>Metres of depth gained per metre along x and z.</summary>
    public Vector2 Slope { get; init; }

    /// <summary>Depth at the origin of the world.</summary>
    public float Depth { get; init; }

    /// <summary>The floor levels off here towards the shore.</summary>
    public float Shallowest { get; init; }

    /// <summary>And here towards the open sea.</summary>
    public float Deepest { get; init; }

    public Vector3 Sand { get; init; }

    /// <summary>Colour of the reef or the stones.</summary>
    public Vector3 Rock { get; init; }

    /// <summary>0 hides the floor, 1 shows it as clearly as the water allows.</summary>
    public float Visibility { get; init; }

    /// <summary>A coral reef that comes up towards +z, the way a <see cref="BreakingWave"/> travels.</summary>
    public static WaterFloor Reef => new()
    {
        Slope = new Vector2(0f, -0.075f),
        Depth = 3.4f,
        Shallowest = 1.5f,
        Deepest = 40f,
        Sand = new Vector3(0.52f, 0.47f, 0.34f),
        Rock = new Vector3(0.115f, 0.088f, 0.042f),
        Visibility = 1f,
    };
}

/// <summary>
/// Open sea to the horizon: a grid that follows the camera, dense under it and
/// coarse far away, lifted by <see cref="OceanWaves"/>.
/// </summary>
/// <remarks>
/// <see cref="WaterSurface"/> simulates a pool of a fixed size. This one has no
/// edge a player can reach, and its height is a formula, so it can be asked for
/// anywhere without a simulation having been there.
/// </remarks>
public sealed class OceanSurface
{
    private readonly float _snap;
    private Vector4 _hole;
    private OpenWaterStyle _style = OpenWaterStyle.TropicalSea;
    private float _bottom = 12f;

    /// <param name="scene">The scene the sea belongs to.</param>
    /// <param name="waves">The trains that lift it.</param>
    /// <param name="extent">Distance from the camera to the edge of the mesh, in metres.</param>
    /// <param name="segments">Cells along each side.</param>
    /// <param name="interactionResolution">Cells of the wake patch along each side.</param>
    /// <param name="detail">Ripples and foam from <see cref="WaterDetail"/>, or null for the standard ones.</param>
    /// <param name="lean">Draws it with <see cref="EffectShaders.Lean"/>, for phones and other modest graphics chips.</param>
    public OceanSurface(Scene scene, OceanWaves waves, float extent = 900f, int segments = 160, int interactionResolution = 96, Texture? detail = null, bool lean = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Waves = waves ?? throw new ArgumentNullException(nameof(waves));
        Atlas = new WaterAtlas(scene, interactionResolution);
        Detail = detail ?? WaterDetail.Create(scene);
        Lean = lean;
        segments = Math.Clamp(segments, 16, 512);

        Shader shader = scene.CreateShader(lean ? EffectShaders.Lean(EffectShaders.Ocean) : EffectShaders.Ocean, name: "threenet.ocean");
        Material = scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.06f) with
        {
            CullMode = CullMode.None,
            Shader = shader,
            BaseColorMap = Detail,
            CustomMap = Atlas.Texture,
        });

        Geometry grid = BuildGrid(scene, extent, segments, out _snap);
        Node = scene.AddMesh(grid, Material, name: "ocean");
        Node.CastShadow = false;
        Apply();
    }

    public OceanWaves Waves { get; }

    public WaterAtlas Atlas { get; }

    /// <summary>The ripples and foam it is drawn with.</summary>
    public Texture Detail { get; }

    /// <summary>True when it is drawn with <see cref="EffectShaders.Lean"/>. A wave that breaks in it follows suit.</summary>
    public bool Lean { get; }

    /// <summary>
    /// The bottom, if it should be seen. It replaces <see cref="BottomDepth"/>, which only tints the water.
    /// </summary>
    public WaterFloor? Floor
    {
        get => Atlas.Floor;
        set => Atlas.Floor = value;
    }

    public Node Node { get; }

    public Material Material { get; }

    /// <summary>The wake and foam around the player.</summary>
    public WaterInteraction Interaction => Atlas.Interaction;

    public OpenWaterStyle Style
    {
        get => _style;
        set
        {
            _style = value;
            Apply();
        }
    }

    /// <summary>Depth of the bottom, which decides how much of its colour shows.</summary>
    public float BottomDepth
    {
        get => _bottom;
        set
        {
            _bottom = value;
            Apply();
        }
    }

    /// <summary>Height of the water at a world position, wakes included.</summary>
    public float HeightAt(float x, float z) => Waves.HeightAt(x, z) + Interaction.HeightAt(x, z);

    /// <summary>
    /// Leaves a rectangle undrawn, for a <see cref="BreakingWaveSurface"/> to
    /// fill. Pass the same corner twice to close it.
    /// </summary>
    public void SetOpening(Vector2 min, Vector2 max)
    {
        _hole = new Vector4(min, max.X, max.Y);
    }

    /// <summary>Moves the grid under the camera and uploads this frame's water.</summary>
    /// <param name="deltaSeconds">Time to advance by; 0 holds the sea still.</param>
    /// <param name="viewer">The camera, or whatever the detail should gather around.</param>
    /// <param name="focus">What the wake patch follows, usually the player.</param>
    public void Update(float deltaSeconds, Vector3 viewer, Vector3 focus)
    {
        Waves.Advance(deltaSeconds);
        Interaction.Follow(focus.X, focus.Z);
        Interaction.Update(deltaSeconds);
        Atlas.Upload(Waves, (float)(Waves.Time % 3600.0));

        // Whole cells at a time, or the vertices would swim across the swell.
        float x = MathF.Round(viewer.X / _snap) * _snap;
        float z = MathF.Round(viewer.Z / _snap) * _snap;
        Node.Position = new Vector3(x, 0f, z);
        Apply();
    }

    private void Apply()
    {
        Vector3 center = Node.Position;
        Material.Options = Material.Options with
        {
            Custom0 = new Vector4(center.X, center.Z, _style.Foam, _style.Ripples),
            Custom1 = new Vector4(_style.DeepColor, _style.Clarity),
            Custom2 = new Vector4(_style.ShallowColor, _bottom),
            Custom3 = _hole,
        };
    }

    /// <summary>
    /// Cells of constant size in the middle, growing towards the rim. The
    /// growth is a cubic, so there is no line where the detail visibly drops.
    /// </summary>
    private static Geometry BuildGrid(Scene scene, float extent, int segments, out float cell)
    {
        int stride = segments + 1;
        float[] axis = new float[stride];
        for (int i = 0; i < stride; i++)
        {
            float t = ((i / (float)segments) * 2f) - 1f;
            axis[i] = ((t * 0.13f) + (t * t * t * 0.87f)) * extent;
        }

        cell = 2f * extent * 0.13f / segments;
        Vertex[] vertices = new Vertex[stride * stride];
        for (int z = 0; z < stride; z++)
        {
            for (int x = 0; x < stride; x++)
            {
                vertices[(z * stride) + x] = new Vertex(
                    new Vector3(axis[x], 0f, axis[z]),
                    Vector3.UnitY,
                    new Vector2(x / (float)segments, z / (float)segments));
            }
        }

        return scene.CreateGeometry(vertices, GridIndices(segments, segments));
    }

    /// <summary>Two counter clockwise triangles per cell, seen from above.</summary>
    internal static uint[] GridIndices(int columns, int rows)
    {
        uint[] indices = new uint[columns * rows * 6];
        uint stride = (uint)columns + 1;
        int index = 0;
        for (uint z = 0; z < rows; z++)
        {
            for (uint x = 0; x < columns; x++)
            {
                uint a = (z * stride) + x;
                uint c = a + stride;
                indices[index++] = a;
                indices[index++] = c;
                indices[index++] = a + 1;
                indices[index++] = a + 1;
                indices[index++] = c;
                indices[index++] = c + 1;
            }
        }

        return indices;
    }
}
