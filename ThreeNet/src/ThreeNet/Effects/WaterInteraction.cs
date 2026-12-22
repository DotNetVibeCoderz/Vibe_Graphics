using System.Numerics;
using System.Runtime.InteropServices;

namespace ThreeNet.Effects;

/// <summary>
/// The one float texture a large water surface reads: wave trains, a patch of
/// interaction around the player and, for a river, its flow map.
/// </summary>
/// <remarks>
/// A custom shader gets a single free texture slot, so everything the water has
/// to know shares it. Row 0 holds the trains and the layout, the next
/// <see cref="WaterInteraction.Resolution"/> rows the interaction patch, and the
/// rows after that the flow map.
/// </remarks>
public sealed class WaterAtlas
{
    internal const int HeaderRows = 2;
    internal const int CountTexel = 16;
    internal const int PatchTexel = 17;
    internal const int FlowTexel = 18;
    internal const int ClockTexel = 19;
    internal const int FloorTexel = 20;

    private readonly float[] _data;

    public WaterAtlas(Scene scene, int interactionResolution = 96, float interactionCell = 0.5f, int flowRows = 0)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Columns = Math.Max(interactionResolution, 64);
        FlowRows = Math.Max(flowRows, 0);
        Rows = HeaderRows + interactionResolution + FlowRows;
        _data = new float[Columns * Rows * 4];
        Interaction = new WaterInteraction(interactionResolution, interactionCell);
        Texture = scene.CreateTexture(Columns, Rows, MemoryMarshal.AsBytes<float>(_data), TextureFormat.Rgba32Float);
        Texture.SetSampler(WrapMode.ClampToEdge, WrapMode.ClampToEdge, linearFilter: false, mipmaps: false, anisotropy: 1);
    }

    public int Columns { get; }

    public int Rows { get; }

    /// <summary>Rows set aside for a flow map.</summary>
    public int FlowRows { get; }

    /// <summary>The wake and foam around the player.</summary>
    public WaterInteraction Interaction { get; }

    /// <summary>The texture to bind as <see cref="MaterialOptions.CustomMap"/>.</summary>
    public Texture Texture { get; }

    internal Span<float> Row(int row) => _data.AsSpan(row * Columns * 4, Columns * 4);

    internal Span<float> FlowRow(int row) => Row(HeaderRows + Interaction.Resolution + row);

    /// <summary>The bottom seen through the water, or null when there is nothing to see.</summary>
    public WaterFloor? Floor { get; set; }

    /// <summary>Uploads the trains, the interaction patch and the clock.</summary>
    public void Upload(OceanWaves? waves, float clock)
    {
        Span<float> header = Row(0);
        if (waves is null)
        {
            header[CountTexel * 4] = 0f;
        }
        else
        {
            waves.Write(header);
        }

        Interaction.Write(this);
        header[(FlowTexel * 4) + 0] = HeaderRows + Interaction.Resolution;
        header[(FlowTexel * 4) + 1] = FlowRows;
        header[ClockTexel * 4] = clock;
        WaterFloor floor = Floor ?? default;
        Span<float> bed = header.Slice(FloorTexel * 4, 16);
        bed[0] = floor.Slope.X;
        bed[1] = floor.Slope.Y;
        bed[2] = floor.Depth;
        bed[3] = floor.Visibility;
        bed[4] = floor.Shallowest;
        bed[5] = MathF.Max(floor.Deepest, floor.Shallowest);
        floor.Sand.CopyTo(bed[8..]);
        floor.Rock.CopyTo(bed[12..]);
        Texture.Update(_data.AsSpan());
    }
}

/// <summary>
/// A square of water that follows the player and remembers what was done to it:
/// wakes that spread as waves, and foam that drifts and fades.
/// </summary>
/// <remarks>
/// <see cref="WaterSimulation"/> is a pool with walls; this is a moving window
/// onto water that has none. It scrolls by whole cells, so nothing swims when it
/// moves, and its rim absorbs instead of reflecting.
/// </remarks>
public sealed class WaterInteraction
{
    private const float StepSeconds = 1f / 30f;

    private float[] _height;
    private float[] _velocity;
    private float[] _foam;
    private float[] _scratch;
    private readonly float[] _rim;
    private float _accumulator;
    private int _originX;
    private int _originZ;
    private bool _placed;

    public WaterInteraction(int resolution = 96, float cell = 0.5f)
    {
        Resolution = Math.Clamp(resolution, 16, 512);
        Cell = MathF.Max(cell, 0.05f);
        int count = Resolution * Resolution;
        _height = new float[count];
        _velocity = new float[count];
        _foam = new float[count];
        _scratch = new float[count];
        _rim = new float[Resolution];
        for (int i = 0; i < Resolution; i++)
        {
            float edge = MathF.Min(i, Resolution - 1 - i) / 10f;
            _rim[i] = Math.Clamp(edge, 0f, 1f);
        }
    }

    public int Resolution { get; }

    /// <summary>Size of one cell in metres.</summary>
    public float Cell { get; }

    /// <summary>How fast ripples travel, in metres per second.</summary>
    public float WaveSpeed { get; set; } = 3.4f;

    /// <summary>What a ripple keeps each second.</summary>
    public float Damping { get; set; } = 0.42f;

    /// <summary>Seconds for foam to fall to about a third.</summary>
    public float FoamLife { get; set; } = 2.6f;

    /// <summary>The current that carries the foam, in metres per second.</summary>
    public Vector2 Drift { get; set; }

    /// <summary>Moves the window so that it is centred on a position.</summary>
    public void Follow(float x, float z)
    {
        int originX = (int)MathF.Floor(x / Cell) - (Resolution / 2);
        int originZ = (int)MathF.Floor(z / Cell) - (Resolution / 2);
        int dx = originX - _originX;
        int dz = originZ - _originZ;
        if (_placed && Math.Abs(dx) < 4 && Math.Abs(dz) < 4)
        {
            return;
        }

        if (!_placed || Math.Abs(dx) >= Resolution || Math.Abs(dz) >= Resolution)
        {
            Clear();
        }
        else
        {
            Shift(ref _height, dx, dz);
            Shift(ref _velocity, dx, dz);
            Shift(ref _foam, dx, dz);
        }

        _originX = originX;
        _originZ = originZ;
        _placed = true;
    }

    /// <summary>Forgets every wake.</summary>
    public void Clear()
    {
        Array.Clear(_height);
        Array.Clear(_velocity);
        Array.Clear(_foam);
    }

    /// <summary>Pushes the water up or down over a disc.</summary>
    public void Push(float x, float z, float radius, float strength) => Stamp(_velocity, x, z, radius, strength, -4f, 4f);

    /// <summary>Whitens the water over a disc.</summary>
    public void AddFoam(float x, float z, float radius, float amount) => Stamp(_foam, x, z, radius, amount, 0f, 1.4f);

    /// <summary>Height of the wake at a world position.</summary>
    public float HeightAt(float x, float z) => Bilinear(_height, x, z);

    /// <summary>Foam at a world position, 0 to about 1.</summary>
    public float FoamAt(float x, float z) => Bilinear(_foam, x, z);

    /// <summary>Steps the patch in fixed steps of a thirtieth of a second.</summary>
    public void Update(float deltaSeconds)
    {
        _accumulator = MathF.Min(_accumulator + deltaSeconds, 0.12f);
        while (_accumulator >= StepSeconds)
        {
            _accumulator -= StepSeconds;
            Step();
        }
    }

    private void Step()
    {
        int n = Resolution;
        float courant = MathF.Min(WaveSpeed * StepSeconds / Cell, 0.65f);
        float c2 = courant * courant;
        float keep = MathF.Pow(Damping, StepSeconds);

        for (int z = 1; z < n - 1; z++)
        {
            int row = z * n;
            for (int x = 1; x < n - 1; x++)
            {
                int i = row + x;
                float laplacian = _height[i - 1] + _height[i + 1] + _height[i - n] + _height[i + n] - (4f * _height[i]);
                _velocity[i] = (_velocity[i] + (c2 * laplacian / StepSeconds)) * keep;
            }
        }

        for (int z = 1; z < n - 1; z++)
        {
            int row = z * n;
            float rimZ = _rim[z];
            for (int x = 1; x < n - 1; x++)
            {
                int i = row + x;
                // The rim swallows whatever reaches it, so there is no wall.
                float rim = MathF.Min(rimZ, _rim[x]);
                _velocity[i] *= rim;
                _height[i] = Math.Clamp((_height[i] + (_velocity[i] * StepSeconds)) * (0.9f + (0.1f * rim)) * 0.996f, -0.6f, 0.6f);
            }
        }

        // Foam rides the current: look back along it for what arrives here.
        float backX = -Drift.X * StepSeconds / Cell;
        float backZ = -Drift.Y * StepSeconds / Cell;
        float fade = MathF.Exp(-StepSeconds / MathF.Max(FoamLife, 0.05f));
        int shiftX = (int)MathF.Floor(backX);
        int shiftZ = (int)MathF.Floor(backZ);
        float fx = backX - shiftX;
        float fz = backZ - shiftZ;
        Array.Clear(_scratch);
        int from = 1 + Math.Max(0, Math.Max(-shiftX, -shiftZ));
        int to = n - 2 - Math.Max(0, Math.Max(shiftX, shiftZ));
        for (int z = from; z < to; z++)
        {
            for (int x = from; x < to; x++)
            {
                int i = ((z + shiftZ) * n) + x + shiftX;
                float top = _foam[i] + ((_foam[i + 1] - _foam[i]) * fx);
                float bottom = _foam[i + n] + ((_foam[i + n + 1] - _foam[i + n]) * fx);
                _scratch[(z * n) + x] = (top + ((bottom - top) * fz)) * fade;
            }
        }

        (_foam, _scratch) = (_scratch, _foam);
    }

    /// <summary>Copies the patch into the atlas: height, foam, slope x, slope z.</summary>
    internal void Write(WaterAtlas atlas)
    {
        int n = Resolution;
        Span<float> header = atlas.Row(0);
        header[(WaterAtlas.PatchTexel * 4) + 0] = _originX * Cell;
        header[(WaterAtlas.PatchTexel * 4) + 1] = _originZ * Cell;
        header[(WaterAtlas.PatchTexel * 4) + 2] = Cell;
        header[(WaterAtlas.PatchTexel * 4) + 3] = n;

        float scale = 0.5f / Cell;
        for (int z = 0; z < n; z++)
        {
            Span<float> row = atlas.Row(WaterAtlas.HeaderRows + z);
            int above = Math.Max(z - 1, 0) * n;
            int below = Math.Min(z + 1, n - 1) * n;
            int here = z * n;
            for (int x = 0; x < n; x++)
            {
                int left = Math.Max(x - 1, 0);
                int right = Math.Min(x + 1, n - 1);
                int t = x * 4;
                row[t] = _height[here + x];
                row[t + 1] = _foam[here + x];
                row[t + 2] = (_height[here + right] - _height[here + left]) * scale;
                row[t + 3] = (_height[below + x] - _height[above + x]) * scale;
            }
        }
    }

    private void Stamp(float[] field, float x, float z, float radius, float amount, float min, float max)
    {
        int n = Resolution;
        float cx = (x / Cell) - _originX - 0.5f;
        float cz = (z / Cell) - _originZ - 0.5f;
        float r = MathF.Max(radius / Cell, 0.8f);
        int x0 = Math.Max(1, (int)MathF.Floor(cx - r));
        int x1 = Math.Min(n - 2, (int)MathF.Ceiling(cx + r));
        int z0 = Math.Max(1, (int)MathF.Floor(cz - r));
        int z1 = Math.Min(n - 2, (int)MathF.Ceiling(cz + r));
        for (int iz = z0; iz <= z1; iz++)
        {
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = (ix - cx) / r;
                float dz = (iz - cz) / r;
                float falloff = 1f - ((dx * dx) + (dz * dz));
                if (falloff > 0f)
                {
                    int i = (iz * n) + ix;
                    field[i] = Math.Clamp(field[i] + (falloff * falloff * amount), min, max);
                }
            }
        }
    }

    private float Bilinear(float[] field, float x, float z)
    {
        int n = Resolution;
        float px = (x / Cell) - _originX - 0.5f;
        float pz = (z / Cell) - _originZ - 0.5f;
        int ix = (int)MathF.Floor(px);
        int iz = (int)MathF.Floor(pz);
        if (ix < 0 || iz < 0 || ix >= n - 1 || iz >= n - 1)
        {
            return 0f;
        }

        float fx = px - ix;
        float fz = pz - iz;
        int i = (iz * n) + ix;
        float top = field[i] + ((field[i + 1] - field[i]) * fx);
        float bottom = field[i + n] + ((field[i + n + 1] - field[i + n]) * fx);
        return top + ((bottom - top) * fz);
    }

    private void Shift(ref float[] field, int dx, int dz)
    {
        int n = Resolution;
        Array.Clear(_scratch);
        for (int z = 0; z < n; z++)
        {
            int source = z + dz;
            if (source < 0 || source >= n)
            {
                continue;
            }

            int start = Math.Max(0, -dx);
            int end = Math.Min(n, n - dx);
            if (end > start)
            {
                Array.Copy(field, (source * n) + start + dx, _scratch, (z * n) + start, end - start);
            }
        }

        (field, _scratch) = (_scratch, field);
    }
}
