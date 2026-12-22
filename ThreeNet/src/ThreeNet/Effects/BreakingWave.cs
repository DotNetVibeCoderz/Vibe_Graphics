using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet.Effects;

/// <summary>A point on a breaking wave with the two directions the surface runs in.</summary>
/// <param name="Position">World position.</param>
/// <param name="Along">Derivative along the crest, per metre.</param>
/// <param name="Down">Derivative along the profile, per unit of the profile coordinate.</param>
public readonly record struct WavePoint(Vector3 Position, Vector3 Along, Vector3 Down)
{
    /// <summary>
    /// The normal on the air side: up on the back of the wave, out of the face,
    /// and downwards under the lip.
    /// </summary>
    public Vector3 Normal
    {
        get
        {
            Vector3 cross = Vector3.Cross(Down, Along);
            float length = cross.Length();
            return length > 1e-6f ? cross / length : Vector3.UnitY;
        }
    }
}

/// <summary>
/// The shape of one breaking wave: a swell that steepens, throws its lip over a
/// barrel and collapses, all along a crest that peels sideways.
/// </summary>
/// <remarks>
/// <para>
/// A height field cannot do this. Inside a barrel there are three heights over
/// one place - floor, wall and roof - so the wave is a profile curve swept along
/// the crest instead. The curve has <see cref="ProfilePoints"/> control points,
/// running from the flat water behind the wave, over the lip, back under it and
/// down the face to the flat water in front.
/// </para>
/// <para>
/// How far along its life each slice of the crest is comes from
/// <see cref="PhaseAt"/>: below 0 the wave is still a wall, around 0.45 the
/// barrel is round, past 1 it is whitewater. Sliding the break point sideways
/// is all it takes to make the wave peel.
/// </para>
/// <para>
/// The class is plain arithmetic and needs no scene, so game code can ride the
/// same curve that <see cref="BreakingWaveSurface"/> draws.
/// </para>
/// </remarks>
public sealed class BreakingWave
{
    /// <summary>Control points of the profile, ends included.</summary>
    public const int ProfilePoints = 16;

    /// <summary>Profile coordinate of the crest.</summary>
    public const float CrestIndex = 5f;

    /// <summary>Profile coordinate of the tip of the lip.</summary>
    public const float LipIndex = 8f;

    /// <summary>Profile coordinate of the roof of the barrel.</summary>
    public const float CeilingIndex = 10f;

    /// <summary>Profile coordinate of the bottom of the face.</summary>
    public const float TroughIndex = 14f;

    // Profiles in units of the wave height, travel direction first. The end
    // points are placed by the extents, so they are zero here.
    private static readonly (float Phase, Vector2[] Points)[] Keys =
    [
        (-3.0f, Shape(-3.4f, .08f, -2.3f, .26f, -1.35f, .56f, -.62f, .86f, -.12f, .985f, .02f, 1f, .10f, .995f, .18f, .985f, .28f, .965f, .44f, .91f, .74f, .76f, 1.15f, .50f, 1.70f, .23f, 2.60f, .03f)),
        (-1.2f, Shape(-3.2f, .08f, -2.1f, .28f, -1.15f, .60f, -.50f, .89f, -.10f, 1.0f, .02f, 1.015f, .09f, 1.0f, .15f, .975f, .21f, .93f, .30f, .84f, .50f, .62f, .82f, .35f, 1.28f, .12f, 2.10f, -.02f)),
        (-.35f, Shape(-3.0f, .08f, -1.9f, .29f, -1.0f, .63f, -.42f, .92f, -.06f, 1.04f, .10f, 1.07f, .20f, 1.05f, .24f, .99f, .22f, .91f, .18f, .79f, .20f, .52f, .36f, .24f, .78f, .03f, 1.60f, -.05f)),
        (.10f, Shape(-2.9f, .08f, -1.8f, .29f, -.92f, .64f, -.36f, .94f, .02f, 1.06f, .34f, 1.08f, .60f, .98f, .72f, .80f, .58f, .82f, .26f, .82f, .04f, .58f, .12f, .24f, .52f, .01f, 1.45f, -.06f)),
        (.45f, Shape(-2.8f, .08f, -1.7f, .29f, -.86f, .64f, -.30f, .94f, .10f, 1.05f, .56f, 1.03f, .95f, .76f, 1.14f, .24f, 1.02f, .42f, .60f, .86f, .06f, .72f, .00f, .34f, .36f, .03f, 1.55f, -.05f)),
        (.78f, Shape(-2.7f, .08f, -1.6f, .28f, -.80f, .61f, -.26f, .88f, .12f, .97f, .58f, .92f, .98f, .62f, 1.24f, -.02f, 1.10f, .28f, .70f, .66f, .22f, .60f, .12f, .32f, .46f, .05f, 1.75f, -.02f)),
        (1.12f, Shape(-2.6f, .07f, -1.5f, .22f, -.75f, .44f, -.24f, .58f, .16f, .66f, .52f, .68f, .84f, .64f, 1.08f, .55f, 1.22f, .47f, 1.33f, .39f, 1.44f, .30f, 1.56f, .21f, 1.74f, .12f, 2.20f, .02f)),
        (2.4f, Shape(-2.6f, .05f, -1.5f, .15f, -.75f, .29f, -.24f, .38f, .16f, .43f, .52f, .45f, .84f, .43f, 1.08f, .38f, 1.24f, .33f, 1.38f, .28f, 1.52f, .22f, 1.68f, .15f, 1.90f, .08f, 2.40f, .01f)),
        (7.0f, Shape(-2.6f, .02f, -1.5f, .06f, -.75f, .11f, -.24f, .14f, .16f, .16f, .52f, .17f, .84f, .16f, 1.08f, .14f, 1.24f, .12f, 1.38f, .10f, 1.52f, .08f, 1.68f, .055f, 1.90f, .03f, 2.40f, .0f)),
    ];

    /// <summary>Height of the wave at the break point, trough level to crest, in metres.</summary>
    public float Height { get; set; } = 3f;

    /// <summary>World z of the crest. The wave travels towards +z.</summary>
    public float CrestZ { get; set; }

    /// <summary>World x where the lip is just starting to throw.</summary>
    public float BreakX { get; set; }

    /// <summary>+1 when the wave peels towards +x, -1 towards -x.</summary>
    public float Peel { get; set; } = 1f;

    /// <summary>Metres of crest between the lip starting to throw and the wave having collapsed.</summary>
    public float PhaseLength { get; set; } = 18f;

    /// <summary>How much height the shoulder loses per phase length away from the break.</summary>
    public float ShoulderFade { get; set; } = 0.11f;

    /// <summary>Rest level of the water, in metres.</summary>
    public float Level { get; set; }

    /// <summary>The stretch of crest that exists; outside it the wave dies into the sea.</summary>
    public float WindowMin { get; set; } = -70f;

    /// <inheritdoc cref="WindowMin"/>
    public float WindowMax { get; set; } = 70f;

    /// <summary>Metres of sea behind the crest that belong to the wave's mesh.</summary>
    public float BackExtent => (3.9f * NominalHeight) + 4f;

    /// <summary>Metres of sea in front of the crest that belong to the wave's mesh.</summary>
    public float FrontExtent => (3.1f * NominalHeight) + 4f;

    /// <summary>The height the extents are sized for, so they do not change as a wave grows.</summary>
    public float NominalHeight { get; set; } = 3f;

    /// <summary>The sea the wave rises out of, or null for flat water.</summary>
    public OceanWaves? Sea { get; set; }

    /// <summary>Where a slice of the crest is in its life: under 0 unbroken, 0.45 barrelling, past 1 whitewater.</summary>
    public float PhaseAt(float x) => (BreakX - x) * Peel / MathF.Max(PhaseLength, 0.1f);

    /// <summary>Height of the wave at a slice of the crest.</summary>
    public float HeightAlong(float x)
    {
        float phase = PhaseAt(x);
        float shoulder = phase < 0f ? 1f / (1f + (-phase * ShoulderFade * 2.2f)) : 1f;
        float taper = Smooth(WindowMin, WindowMin + 22f, x) * (1f - Smooth(WindowMax - 22f, WindowMax, x));
        return Height * shoulder * taper;
    }

    /// <summary>The surface at a place along the crest and along the profile (0..15).</summary>
    public WavePoint Evaluate(float x, float index)
    {
        Vector3 here = PointAt(x, index);
        const float dx = 0.25f, di = 0.04f;
        float before = MathF.Max(index - di, 0f);
        float after = MathF.Min(index + di, ProfilePoints - 1);
        Vector3 along = (PointAt(x + dx, index) - PointAt(x - dx, index)) / (2f * dx);
        Vector3 down = (PointAt(x, after) - PointAt(x, before)) / (after - before);
        return new WavePoint(here, along, down);
    }

    /// <summary>World position of a point on the wave.</summary>
    public Vector3 PointAt(float x, float index)
    {
        Span<Vector2> profile = stackalloc Vector2[ProfilePoints];
        Profile(x, profile);
        Vector2 local = Spline(profile, index);
        return Place(x, index, local);
    }

    /// <summary>
    /// The highest part of the wave over a place, which is what something falling
    /// out of the air lands on. Returns the profile coordinate.
    /// </summary>
    public float IndexUnder(float x, float z)
    {
        Span<Vector2> profile = stackalloc Vector2[ProfilePoints];
        Profile(x, profile);
        float target = z - CrestZ;
        float best = target < 0f ? 0f : ProfilePoints - 1;
        float bestHeight = float.NegativeInfinity;
        Vector2 previous = profile[0];
        const int steps = 60;
        for (int i = 1; i <= steps; i++)
        {
            float index = i / (float)steps * (ProfilePoints - 1);
            Vector2 point = Spline(profile, index);
            float low = MathF.Min(previous.X, point.X);
            float high = MathF.Max(previous.X, point.X);
            if (target >= low && target <= high)
            {
                float t = high - low > 1e-5f ? (target - previous.X) / (point.X - previous.X) : 0f;
                float height = previous.Y + ((point.Y - previous.Y) * t);
                if (height > bestHeight)
                {
                    bestHeight = height;
                    best = (i - 1 + t) / steps * (ProfilePoints - 1);
                }
            }

            previous = point;
        }

        return best;
    }

    /// <summary>
    /// Fills in the control points of one slice, in metres relative to the crest
    /// and the rest level: x is the travel direction, y is up.
    /// </summary>
    public void Profile(float x, Span<Vector2> points)
    {
        float phase = PhaseAt(x);
        float height = HeightAlong(x);

        int key = 0;
        while (key < Keys.Length - 2 && phase > Keys[key + 1].Phase)
        {
            key++;
        }

        (float fromPhase, Vector2[] from) = Keys[key];
        (float toPhase, Vector2[] to) = Keys[key + 1];
        float t = Math.Clamp((phase - fromPhase) / (toPhase - fromPhase), 0f, 1f);
        for (int i = 1; i < ProfilePoints - 1; i++)
        {
            points[i] = Vector2.Lerp(from[i], to[i], t) * height;
        }

        points[0] = new Vector2(-BackExtent, 0f);
        points[ProfilePoints - 1] = new Vector2(FrontExtent, 0f);
    }

    /// <summary>Puts a profile point into the world and onto the swell it rides.</summary>
    internal Vector3 Place(float x, float index, Vector2 local)
    {
        float z = CrestZ + local.X;
        float sea = 0f;
        if (Sea is not null)
        {
            // Flat out at the seams so the two meshes meet; calmer on the wave,
            // where the swell would otherwise dent the barrel.
            float edge = MathF.Min(index, ProfilePoints - 1 - index);
            float share = 1f - (0.75f * Smooth(0f, 2.2f, edge));
            sea = Sea.HeightAt(x, z) * share;
        }

        return new Vector3(x, Level + local.Y + sea, z);
    }

    /// <summary>Uniform Catmull-Rom through the control points.</summary>
    internal static Vector2 Spline(ReadOnlySpan<Vector2> points, float index)
    {
        index = Math.Clamp(index, 0f, points.Length - 1);
        int i = Math.Min((int)index, points.Length - 2);
        float t = index - i;
        Vector2 p1 = points[i];
        Vector2 p2 = points[i + 1];
        // The first and last spans are long and flat; a phantom neighbour on the
        // same line keeps them from bulging.
        Vector2 p0 = i > 0 ? points[i - 1] : p1 - ((p2 - p1) * 0.2f);
        Vector2 p3 = i + 2 < points.Length ? points[i + 2] : p2 + ((p2 - p1) * 0.2f);
        if (i <= 1)
        {
            p0 = p1 - (Vector2.Normalize(p2 - p1 + new Vector2(1e-5f, 0f)) * (p2 - p1).Length() * 0.5f);
        }

        if (i >= points.Length - 3)
        {
            p3 = p2 + ((p2 - p1) * 0.5f);
        }

        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * ((2f * p1) + ((p2 - p0) * t) + (((2f * p0) - (5f * p1) + (4f * p2) - p3) * t2)
            + (((3f * p1) - p0 - (3f * p2) + p3) * t3));
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / MathF.Max(to - from, 1e-5f), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static Vector2[] Shape(params float[] values)
    {
        Vector2[] points = new Vector2[ProfilePoints];
        for (int i = 0; i < values.Length / 2; i++)
        {
            points[i + 1] = new Vector2(values[i * 2], values[(i * 2) + 1]);
        }

        return points;
    }
}

/// <summary>
/// Draws a <see cref="BreakingWave"/> and cuts the hole in the sea it stands in.
/// </summary>
/// <remarks>
/// The mesh is rebuilt on the CPU every frame. It is a few thousand vertices, and
/// it means the surface on screen is the surface <see cref="BreakingWave.Evaluate"/>
/// returns, overhang included, with no second copy of the shape in a shader.
/// </remarks>
public sealed class BreakingWaveSurface
{
    private const float SkirtDepth = 1.5f;
    private readonly OceanSurface _sea;
    private readonly int _columns;
    private readonly int _slices;
    private readonly Vertex[] _vertices;
    private readonly uint[] _triangles;
    private readonly float[] _index;
    private readonly Geometry _geometry;

    /// <param name="scene">The scene the wave belongs to.</param>
    /// <param name="sea">The sea it breaks on; the two share waves, wakes and colours.</param>
    /// <param name="wave">The shape to draw.</param>
    /// <param name="columns">Slices along the crest.</param>
    /// <param name="slices">Points along each profile.</param>
    public BreakingWaveSurface(Scene scene, OceanSurface sea, BreakingWave wave, int columns = 160, int slices = 44)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _sea = sea ?? throw new ArgumentNullException(nameof(sea));
        Wave = wave ?? throw new ArgumentNullException(nameof(wave));
        wave.Sea ??= sea.Waves;
        _columns = Math.Clamp(columns, 16, 512);
        // One row more at either end: a skirt, see Rebuild.
        _slices = Math.Clamp(slices, 16, 128) + 2;
        _vertices = new Vertex[(_columns + 1) * (_slices + 1)];
        _index = new float[_slices + 1];
        for (int i = 0; i <= _slices; i++)
        {
            // Two thirds of the points go where the curve is tight: lip, roof
            // and face.
            float t = Math.Clamp((i - 1) / (float)(_slices - 2), 0f, 1f);
            _index[i] = t < 0.2f ? t / 0.2f * 4f : 4f + ((t - 0.2f) / 0.8f * 11f);
        }

        Shader shader = scene.CreateShader(sea.Lean ? EffectShaders.Lean(EffectShaders.BreakingWave) : EffectShaders.BreakingWave, name: "threenet.breaking-wave");
        Material = scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.07f) with
        {
            CullMode = CullMode.None,
            Shader = shader,
            BaseColorMap = sea.Detail,
            CustomMap = sea.Atlas.Texture,
        });
        Rebuild();
        _triangles = OceanSurface.GridIndices(_slices, _columns);
        _geometry = scene.CreateGeometry(_vertices, _triangles);
        Node = scene.AddMesh(_geometry, Material, name: "breaking wave");
        Node.CastShadow = false;
    }

    public BreakingWave Wave { get; }

    public Node Node { get; }

    public Material Material { get; }

    /// <summary>How fast water is drawn up the face, in metres per second. Usually the wave's own speed.</summary>
    public float FaceSpeed { get; set; } = 7f;

    /// <summary>Shows or hides the wave, closing the opening in the sea with it.</summary>
    public bool Visible { get; private set; } = true;

    public void SetVisible(bool visible)
    {
        Visible = visible;
        Node.Visible = visible;
        if (!visible)
        {
            _sea.SetOpening(Vector2.Zero, Vector2.Zero);
        }
    }

    /// <summary>Rebuilds the mesh from the wave's current state. Call it before the sea's own update.</summary>
    public void Update()
    {
        if (!Visible)
        {
            return;
        }

        Rebuild();
        _geometry.Update(_vertices, _triangles);

        // The two meshes carry the same swell at different resolutions, so they
        // pass a little over and under each other: overlap them, or it shows.
        const float overlap = 2f;
        _sea.SetOpening(
            new Vector2(Wave.WindowMin + overlap, Wave.CrestZ - Wave.BackExtent + overlap),
            new Vector2(Wave.WindowMax - overlap, Wave.CrestZ + Wave.FrontExtent - overlap));

        OpenWaterStyle style = _sea.Style;
        Material.Options = Material.Options with
        {
            Custom0 = new Vector4(Wave.BreakX, Wave.Peel, Wave.PhaseLength, MathF.Max(Wave.Height, 0.2f)),
            Custom1 = new Vector4(style.DeepColor, style.Clarity),
            Custom2 = new Vector4(style.ShallowColor, style.Foam),
            Custom3 = new Vector4(FaceSpeed, style.Ripples, Wave.Level, _sea.BottomDepth),
        };
    }

    private void Rebuild()
    {
        int stride = _slices + 1;
        Parallel.For(0, _columns + 1, column =>
        {
            Span<Vector2> profile = stackalloc Vector2[BreakingWave.ProfilePoints];
            float x = Wave.WindowMin + ((Wave.WindowMax - Wave.WindowMin) * column / _columns);
            Wave.Profile(x, profile);
            Span<Vertex> row = _vertices.AsSpan(column * stride, stride);
            for (int i = 0; i < stride; i++)
            {
                Vector2 local = BreakingWave.Spline(profile, _index[i]);
                row[i].Position = Wave.Place(x, _index[i], local);
                row[i].TexCoord = new Vector2(x, _index[i] / (BreakingWave.ProfilePoints - 1));
                row[i].Tangent = new Vector4(1f, 0f, 0f, 1f);
            }

            // The skirt closes the gap where the sea's coarser mesh dips below the edge of this one.
            row[0].Position.Y -= SkirtDepth;
            row[stride - 1].Position.Y -= SkirtDepth;
        });

        Parallel.For(0, _columns + 1, column =>
        {
            int left = Math.Max(column - 1, 0) * stride;
            int right = Math.Min(column + 1, _columns) * stride;
            int here = column * stride;
            for (int i = 0; i < stride; i++)
            {
                int before = Math.Clamp(i - 1, 1, stride - 3);
                int after = Math.Clamp(i + 1, 2, stride - 2);
                Vector3 along = _vertices[right + i].Position - _vertices[left + i].Position;
                Vector3 down = _vertices[here + after].Position - _vertices[here + before].Position;
                Vector3 normal = Vector3.Cross(down, along);
                float length = normal.Length();
                _vertices[here + i].Normal = length > 1e-6f ? normal / length : Vector3.UnitY;
            }
        });
    }
}
