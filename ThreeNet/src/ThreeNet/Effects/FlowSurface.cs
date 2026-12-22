using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet.Effects;

/// <summary>One cross section of a river.</summary>
/// <param name="Center">Middle of the channel at the water's rest level.</param>
/// <param name="Tangent">Downstream direction on the xz plane.</param>
/// <param name="HalfWidth">Distance from the middle to the edge of the water, in metres.</param>
public readonly record struct RiverSection(Vector3 Center, Vector2 Tangent, float HalfWidth);

/// <summary>What the water is doing at one place of a river.</summary>
/// <param name="Foam">0 is clear, 1 white.</param>
/// <param name="Speed">Speed of the current, in metres per second.</param>
/// <param name="Waves">Amplitude of the river's own waves, in metres.</param>
/// <param name="Depth">Depth of the water, in metres.</param>
public readonly record struct FlowCell(float Foam, float Speed, float Waves, float Depth);

/// <summary>
/// Running water: a ribbon along a channel with a flow map that says where it is
/// fast, deep, rough and white.
/// </summary>
/// <remarks>
/// <para>
/// The mesh carries the shape of the river - bends, falls, width - and the flow
/// map everything that varies across it. The map is evaluated by the shader and
/// by <see cref="WaveHeight"/> with the same arithmetic, so a raft floats on the
/// standing wave the player sees coming.
/// </para>
/// <para>Rows are evenly spaced along the river; <see cref="RowSpacing"/> metres apart.</para>
/// </remarks>
public sealed class FlowSurface
{
    /// <summary>Columns of the flow map across the river.</summary>
    public const int FlowColumns = 24;

    private readonly RiverSection[] _sections;
    private readonly FlowCell[] _cells;
    private OpenWaterStyle _style = OpenWaterStyle.MountainRiver;
    private double _clock;

    /// <param name="scene">The scene the river belongs to.</param>
    /// <param name="sections">Cross sections, evenly spaced from source to mouth.</param>
    /// <param name="rowSpacing">Distance between them, in metres.</param>
    /// <param name="flow">Describes the water at a row and at a position across, -1 to 1.</param>
    /// <param name="subdivision">Mesh rows per section; 2 is enough for rapids seen from a raft.</param>
    /// <param name="columns">Mesh columns across the river.</param>
    /// <param name="interactionResolution">Cells of the wake patch along each side.</param>
    /// <param name="detail">Ripples and foam from <see cref="WaterDetail"/>, or null for the standard ones.</param>
    /// <param name="lean">Draws it with <see cref="EffectShaders.Lean"/>, for phones and other modest graphics chips.</param>
    public FlowSurface(
        Scene scene,
        IReadOnlyList<RiverSection> sections,
        float rowSpacing,
        Func<int, float, FlowCell> flow,
        int subdivision = 2,
        int columns = 24,
        int interactionResolution = 96,
        Texture? detail = null,
        bool lean = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(flow);
        if (sections.Count < 4)
        {
            throw new ArgumentException("A river needs at least four cross sections.", nameof(sections));
        }

        _sections = [.. sections];
        RowSpacing = MathF.Max(rowSpacing, 0.05f);
        Atlas = new WaterAtlas(scene, interactionResolution, 0.5f, _sections.Length);
        _cells = new FlowCell[_sections.Length * FlowColumns];
        for (int row = 0; row < _sections.Length; row++)
        {
            Span<float> texels = Atlas.FlowRow(row);
            for (int column = 0; column < FlowColumns; column++)
            {
                FlowCell cell = flow(row, ((column / (float)(FlowColumns - 1)) * 2f) - 1f);
                _cells[(row * FlowColumns) + column] = cell;
                texels[(column * 4) + 0] = cell.Foam;
                texels[(column * 4) + 1] = cell.Speed;
                texels[(column * 4) + 2] = cell.Waves;
                texels[(column * 4) + 3] = cell.Depth;
            }

            RiverSection section = _sections[row];
            texels[(FlowColumns * 4) + 0] = section.HalfWidth;
            texels[(FlowColumns * 4) + 2] = section.Tangent.X;
            texels[(FlowColumns * 4) + 3] = section.Tangent.Y;
        }

        for (int row = 0; row < _sections.Length; row++)
        {
            Atlas.FlowRow(row)[(FlowColumns * 4) + 1] = Drift(row);
        }

        Shader shader = scene.CreateShader(lean ? EffectShaders.Lean(EffectShaders.Flow) : EffectShaders.Flow, name: "threenet.flow");
        Material = scene.CreateMaterial(MaterialOptions.Pbr(Vector4.One, 0f, 0.06f) with
        {
            AlphaMode = AlphaMode.Blend,
            CullMode = CullMode.None,
            // It hides what is under it, so particles behind a crest stay behind it.
            DepthWrite = true,
            RenderOrder = -10,
            Shader = shader,
            BaseColorMap = detail ?? WaterDetail.Create(scene),
            CustomMap = Atlas.Texture,
        });
        Node = scene.CreateNode(name: "river");
        BuildMesh(scene, Math.Clamp(subdivision, 1, 8), Math.Clamp(columns, 4, 96));
        Apply();
    }

    public Node Node { get; }

    public Material Material { get; }

    public WaterAtlas Atlas { get; }

    /// <summary>The stones of the bed, if they should be seen. Its slope and depths are not used: a river knows its depth.</summary>
    public WaterFloor? Bed
    {
        get => Atlas.Floor;
        set => Atlas.Floor = value;
    }

    /// <summary>The wake and foam around the player.</summary>
    public WaterInteraction Interaction => Atlas.Interaction;

    /// <summary>Metres between two cross sections.</summary>
    public float RowSpacing { get; }

    /// <summary>Length of the river, in metres.</summary>
    public float Length => (_sections.Length - 1) * RowSpacing;

    public OpenWaterStyle Style
    {
        get => _style;
        set
        {
            _style = value;
            Apply();
        }
    }

    /// <summary>How opaque deep water is. Under 1 the bottom shows.</summary>
    public float Opacity { get; set; } = 0.97f;

    /// <summary>
    /// Height and slope (across, along) of river waves of unit amplitude. This
    /// is <c>tn_river</c> in <see cref="EffectShaders.FlowWaves"/>, term by term.
    /// </summary>
    public static Vector3 Ripple(float across, float along, float time)
    {
        float a = (along * 1.18f) + (0.8f * MathF.Sin(across * 0.37f)) - (time * 0.5f);
        float b = (along * 0.71f) - (across * 0.46f) + (time * 1.9f);
        float c = (across * 0.93f) + (along * 0.33f) - (time * 2.6f);
        float e = (along * 2.35f) + (across * 0.6f) - (time * 3.7f);
        (float sa, float ca) = MathF.SinCos(a);
        (float sb, float cb) = MathF.SinCos(b);
        (float sc, float cc) = MathF.SinCos(c);
        (float se, float ce) = MathF.SinCos(e);
        return new Vector3(
            (0.50f * sa) + (0.27f * sb) + (0.21f * sc) + (0.12f * se),
            (0.50f * ca * 0.296f * MathF.Cos(across * 0.37f)) - (0.27f * 0.46f * cb) + (0.21f * 0.93f * cc) + (0.12f * 0.6f * ce),
            (0.50f * 1.18f * ca) + (0.27f * 0.71f * cb) + (0.21f * 0.33f * cc) + (0.12f * 2.35f * ce));
    }

    /// <summary>The river's clock, which the shader reads too.</summary>
    public float Clock => (float)(_clock % 3600.0);

    /// <summary>
    /// Height of the river's own waves above its rest level. <paramref name="across"/>
    /// is in metres from the middle, positive to the right looking downstream.
    /// </summary>
    public float WaveHeight(float along, float across)
    {
        FlowCell cell = Sample(along, across);
        return cell.Waves <= 0f ? 0f : Ripple(across, along, Clock).X * cell.Waves;
    }

    /// <summary>The flow map at a place, interpolated the way the shader does it.</summary>
    public FlowCell Sample(float along, float across)
    {
        float v = Math.Clamp(along / RowSpacing, 0f, _sections.Length - 1.001f);
        int row = (int)v;
        float fv = v - row;
        float half = _sections[row].HalfWidth + ((_sections[row + 1].HalfWidth - _sections[row].HalfWidth) * fv);
        float u = Math.Clamp((across / MathF.Max(half, 0.1f) * 0.5f) + 0.5f, 0f, 1f) * (FlowColumns - 1.001f);
        int column = (int)u;
        float fu = u - column;
        FlowCell top = Mix(_cells[(row * FlowColumns) + column], _cells[(row * FlowColumns) + column + 1], fu);
        FlowCell bottom = Mix(_cells[((row + 1) * FlowColumns) + column], _cells[((row + 1) * FlowColumns) + column + 1], fu);
        return Mix(top, bottom, fv);
    }

    /// <summary>Advances the water and uploads it.</summary>
    public void Update(float deltaSeconds, Vector3 focus)
    {
        _clock += deltaSeconds;
        Interaction.Follow(focus.X, focus.Z);
        Interaction.Update(deltaSeconds);
        Atlas.Upload(null, Clock);
    }

    /// <summary>
    /// How fast the pattern on the water travels past a row. The true current stops
    /// at the banks and behind every rock; a pattern carried by it would shear into threads.
    /// </summary>
    private float Drift(int row)
    {
        const int reach = 5;
        float sum = 0f;
        int count = 0;
        for (int near = Math.Max(row - reach, 0); near <= Math.Min(row + reach, _sections.Length - 1); near++)
        {
            for (int column = FlowColumns / 4; column < FlowColumns * 3 / 4; column++)
            {
                sum += _cells[(near * FlowColumns) + column].Speed;
                count++;
            }
        }

        return sum / count;
    }

    private static FlowCell Mix(in FlowCell a, in FlowCell b, float t) => new(
        a.Foam + ((b.Foam - a.Foam) * t),
        a.Speed + ((b.Speed - a.Speed) * t),
        a.Waves + ((b.Waves - a.Waves) * t),
        a.Depth + ((b.Depth - a.Depth) * t));

    private void Apply() => Material.Options = Material.Options with
    {
        Custom0 = new Vector4(RowSpacing, _style.Foam, _style.Ripples, 0.35f),
        Custom1 = new Vector4(_style.DeepColor, _style.Clarity),
        Custom2 = new Vector4(_style.ShallowColor, Opacity),
        Custom3 = new Vector4(_style.FilmColor, _style.Film),
    };

    /// <summary>
    /// Builds the ribbon in stretches of a few dozen metres, so the parts of the
    /// river behind the camera are culled instead of drawn.
    /// </summary>
    private void BuildMesh(Scene scene, int subdivision, int columns)
    {
        const int sectionsPerChunk = 24;
        int stride = columns + 1;
        for (int start = 0; start < _sections.Length - 1; start += sectionsPerChunk)
        {
            int end = Math.Min(start + sectionsPerChunk, _sections.Length - 1);
            int rows = (end - start) * subdivision;
            Vertex[] vertices = new Vertex[(rows + 1) * stride];
            for (int r = 0; r <= rows; r++)
            {
                float v = start + (r / (float)subdivision);
                RiverSection section = SectionAt(v);
                RiverSection next = SectionAt(v + 0.5f);
                RiverSection previous = SectionAt(v - 0.5f);
                Vector3 downstream = next.Center - previous.Center;
                Vector3 right = new(-section.Tangent.Y, 0f, section.Tangent.X);
                Vector3 normal = Vector3.Normalize(Vector3.Cross(right, downstream));
                if (normal.Y < 0f)
                {
                    normal = -normal;
                }

                for (int c = 0; c <= columns; c++)
                {
                    float u = ((c / (float)columns) * 2f) - 1f;
                    vertices[(r * stride) + c] = new Vertex(
                        section.Center + (right * (u * section.HalfWidth)),
                        normal,
                        new Vector2(u, v * RowSpacing));
                }
            }

            Node chunk = scene.AddMesh(scene.CreateGeometry(vertices, OceanSurface.GridIndices(columns, rows)), Material, Node, "river water");
            chunk.CastShadow = false;
        }
    }

    private RiverSection SectionAt(float v)
    {
        v = Math.Clamp(v, 0f, _sections.Length - 1.001f);
        int row = (int)v;
        float t = v - row;
        RiverSection a = _sections[row];
        RiverSection b = _sections[row + 1];
        Vector2 tangent = Vector2.Lerp(a.Tangent, b.Tangent, t);
        return new RiverSection(
            Vector3.Lerp(a.Center, b.Center, t),
            tangent.LengthSquared() > 1e-8f ? Vector2.Normalize(tangent) : a.Tangent,
            a.HalfWidth + ((b.HalfWidth - a.HalfWidth) * t));
    }
}
