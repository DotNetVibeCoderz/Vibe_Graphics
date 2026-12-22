using System.Numerics;

namespace ThreeNet.Effects;

/// <summary>One train of waves crossing open water.</summary>
/// <param name="Direction">Where the train is heading, on the xz plane.</param>
/// <param name="Amplitude">Half the height from trough to crest, in metres.</param>
/// <param name="Length">Distance between crests, in metres.</param>
/// <param name="Sharpness">0.1 is a sine, 1 a rolling swell, 2.5 a steep wind wave with a flat trough.</param>
/// <param name="Phase">Offset in radians, so that trains do not all start on a crest.</param>
/// <param name="SpeedScale">Multiplies the speed deep water gives a wave of this length.</param>
public readonly record struct WaveTrain(
    Vector2 Direction,
    float Amplitude,
    float Length,
    float Sharpness = 1f,
    float Phase = 0f,
    float SpeedScale = 1f);

/// <summary>
/// Open water as a sum of peaked wave trains that the CPU and the GPU evaluate
/// from the same numbers.
/// </summary>
/// <remarks>
/// <para>
/// Each train is <c>gain * (exp(s * (sin θ - 1)) - mean)</c>, which has the sharp
/// crest and flat trough of real water without moving anything sideways. That
/// last part is the point: a Gerstner wave also shifts points along x and z, so
/// asking it for the height at a place means solving for which point landed
/// there. This one is a plain function of position, so
/// <see cref="HeightAt"/> is exact and a boat sits on the surface that is drawn.
/// </para>
/// <para>
/// The phases are advanced here and uploaded, rather than recomputed from a
/// clock in the shader, so the two never drift apart - pausing, slow motion and
/// replays included. Speeds follow the deep water relation ω² = g·k: long swell
/// outruns short chop, which is what keeps the sum from looking like one
/// pattern sliding along.
/// </para>
/// </remarks>
public sealed class OceanWaves
{
    /// <summary>The most trains a surface can carry.</summary>
    public const int MaxTrains = 8;

    private const float Gravity = 9.81f;

    private readonly WaveTrain[] _trains;
    private readonly Vector2[] _wave;
    private readonly double[] _theta;
    private readonly double[] _omega;
    private readonly float[] _gain;
    private readonly float[] _mean;
    private float _strength = 1f;

    public OceanWaves(params WaveTrain[] trains)
    {
        ArgumentNullException.ThrowIfNull(trains);
        if (trains.Length > MaxTrains)
        {
            throw new ArgumentException($"At most {MaxTrains} wave trains are supported.", nameof(trains));
        }

        _trains = [.. trains];
        _wave = new Vector2[trains.Length];
        _theta = new double[trains.Length];
        _omega = new double[trains.Length];
        _gain = new float[trains.Length];
        _mean = new float[trains.Length];

        for (int i = 0; i < trains.Length; i++)
        {
            WaveTrain train = trains[i];
            float k = MathF.Tau / MathF.Max(train.Length, 0.05f);
            Vector2 direction = train.Direction.LengthSquared() > 1e-8f ? Vector2.Normalize(train.Direction) : Vector2.UnitX;
            float sharpness = Math.Clamp(train.Sharpness, 0.05f, 6f);
            _wave[i] = direction * k;
            _theta[i] = train.Phase;
            _omega[i] = Math.Sqrt(Gravity * k) * train.SpeedScale;
            // The exponential runs from e^-2s to 1; scale that to trough-to-crest.
            _gain[i] = 2f * train.Amplitude / (1f - MathF.Exp(-2f * sharpness));
            // Its average over a period, so the water keeps its level.
            _mean[i] = MathF.Exp(-sharpness) * BesselI0(sharpness);
            _trains[i] = train with { Direction = direction, Sharpness = sharpness };
        }
    }

    public IReadOnlyList<WaveTrain> Trains => _trains;

    /// <summary>Seconds of wave time that have passed.</summary>
    public double Time { get; private set; }

    /// <summary>Scales every train at once: 0 is a mirror, 1 the sea as described.</summary>
    public float Strength
    {
        get => _strength;
        set => _strength = MathF.Max(value, 0f);
    }

    /// <summary>
    /// A believable sea from a few numbers: a long swell, a shorter one crossing
    /// it, and wind waves fanned around the wind.
    /// </summary>
    public static OceanWaves FromWind(
        Vector2 swellDirection,
        float swellHeight,
        float swellLength,
        Vector2 windDirection,
        float windSpeed,
        int seed = 7,
        int trains = 6)
    {
        trains = Math.Clamp(trains, 2, MaxTrains);
        Random random = new(seed);
        WaveTrain[] result = new WaveTrain[trains];
        result[0] = new WaveTrain(swellDirection, swellHeight * 0.5f, swellLength, 1.2f, Roll());
        result[1] = new WaveTrain(Turn(swellDirection, 0.45f), swellHeight * 0.18f, swellLength * 0.58f, 0.9f, Roll());

        // Fully developed wind waves are a few centimetres high at 3 m/s and
        // about a metre at 12; each shorter train carries less of it.
        float amplitude = 0.0052f * windSpeed * windSpeed * 0.5f;
        float length = Math.Clamp(windSpeed * 1.35f, 3f, 24f);
        for (int i = 2; i < trains; i++)
        {
            float fan = (((i % 2) * 2) - 1) * (0.25f + (0.32f * (i - 2)));
            result[i] = new WaveTrain(Turn(windDirection, fan), MathF.Min(amplitude, length * 0.035f), length, 1.5f, Roll());
            amplitude *= 0.58f;
            length *= 0.57f;
        }

        return new OceanWaves(result);

        float Roll() => (float)(random.NextDouble() * Math.Tau);
    }

    /// <summary>Moves every train along.</summary>
    public void Advance(float deltaSeconds)
    {
        Time += deltaSeconds;
        for (int i = 0; i < _theta.Length; i++)
        {
            // Wrapped in double precision: a float phase would start to step
            // visibly after a quarter of an hour.
            _theta[i] = Math.IEEERemainder(_theta[i] - (_omega[i] * deltaSeconds), Math.Tau);
        }
    }

    /// <summary>Height of the surface above rest at a world position.</summary>
    public float HeightAt(float x, float z)
    {
        float height = 0f;
        for (int i = 0; i < _wave.Length; i++)
        {
            float phase = (_wave[i].X * x) + (_wave[i].Y * z) + (float)_theta[i];
            height += _gain[i] * (MathF.Exp(_trains[i].Sharpness * (MathF.Sin(phase) - 1f)) - _mean[i]);
        }

        return height * _strength;
    }

    /// <summary>Height and its slope along x and z.</summary>
    public Vector3 Sample(float x, float z)
    {
        Vector3 sum = default;
        for (int i = 0; i < _wave.Length; i++)
        {
            float sharpness = _trains[i].Sharpness;
            float phase = (_wave[i].X * x) + (_wave[i].Y * z) + (float)_theta[i];
            (float sin, float cos) = MathF.SinCos(phase);
            float e = MathF.Exp(sharpness * (sin - 1f));
            float slope = _gain[i] * sharpness * cos * e;
            sum.X += _gain[i] * (e - _mean[i]);
            sum.Y += _wave[i].X * slope;
            sum.Z += _wave[i].Y * slope;
        }

        return sum * _strength;
    }

    /// <summary>Surface normal at a world position.</summary>
    public Vector3 NormalAt(float x, float z)
    {
        Vector3 sample = Sample(x, z);
        return Vector3.Normalize(new Vector3(-sample.Y, 1f, -sample.Z));
    }

    /// <summary>Writes the trains into the first row of a water atlas.</summary>
    internal void Write(Span<float> row)
    {
        for (int i = 0; i < _wave.Length; i++)
        {
            Span<float> texels = row.Slice(i * 8, 8);
            texels[0] = _wave[i].X;
            texels[1] = _wave[i].Y;
            texels[2] = (float)_theta[i];
            texels[3] = _gain[i] * _strength;
            texels[4] = _trains[i].Sharpness;
            texels[5] = _mean[i];
            // Trains too short for the far mesh fade out before they alias.
            texels[6] = _trains[i].Length * 14f;
            texels[7] = 0f;
        }

        row[WaterAtlas.CountTexel * 4] = _wave.Length;
    }

    private static Vector2 Turn(Vector2 direction, float angle)
    {
        (float sin, float cos) = MathF.SinCos(angle);
        return new Vector2((direction.X * cos) - (direction.Y * sin), (direction.X * sin) + (direction.Y * cos));
    }

    /// <summary>Modified Bessel function of the first kind, order zero, by its series.</summary>
    private static float BesselI0(float x)
    {
        double sum = 1, term = 1, half = x * 0.5;
        for (int k = 1; k < 24; k++)
        {
            term *= half / k;
            sum += term * term;
        }

        return (float)sum;
    }
}
