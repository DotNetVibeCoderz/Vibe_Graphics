using System.Numerics;
using MotoCross.Game.Audio;
using ThreeNet;

namespace MotoCross.Game;

public enum CameraMode
{
    Chase,
    Cockpit,
    Cinematic,
    PondShowcase,
}

public enum TimeOfDay
{
    Morning,
    Noon,
    Sunset,
    Night,
}

/// <summary>
/// Owns the scene, the bike, the race and the presentation state. The Avalonia
/// window only forwards input and draws the HUD on top of what this produces.
/// </summary>
public sealed class GameWorld : IDisposable
{
    private readonly Scene _scene;
    private readonly Track _track;
    private readonly TerrainField _terrain;
    private readonly WorldBuilder _world;
    private readonly BikeRig _rig;
    private readonly BikePhysics _bike;
    private readonly DustSystem _dust;
    private readonly RaceState _race;
    private readonly GameAudio _audio;
    private readonly Node _camera;
    private readonly Node _sun;
    private readonly Node _fill;
    private readonly List<Node> _skidPool = [];
    private int _skidCursor;
    private Vector3 _lastSkidPos;
    private bool _hasLastSkid;
    private Texture? _bakedProbeCube;
    private Texture? _bakedWallLightmap;

    private Vector3 _cameraPosition;
    private Vector3 _cameraTarget;
    private float _shake;
    private float _dustTimer;
    private float _respawnDistance;

    public GameWorld()
    {
        _scene = new Scene();
        _track = new Track();
        _terrain = new TerrainField(_track);
        _world = new WorldBuilder(_scene, _terrain);
        _world.Build();

        _rig = new BikeRig(_scene);
        _bike = new BikePhysics(_terrain);
        _dust = new DustSystem(_scene);
        _race = new RaceState(_track);
        _audio = new GameAudio();

        _sun = _scene.AddLight(
            Light.Directional(new Vector3(1f, 0.96f, 0.88f), 3.4f) with
            {
                CastShadow = true,
                ShadowNormalBias = 2.2f,
            },
            name: "sun");
        _fill = _scene.AddLight(Light.Directional(new Vector3(0.45f, 0.55f, 0.75f), 0.7f), name: "fill");
        _fill.LookAt(new Vector3(1f, -0.4f, 1f));

        _camera = _scene.AddCamera(ThreeNet.Camera.Perspective(68f * (MathF.PI / 180f), 0.2f, 600f));

        WarmRaceLut = CreateMotorsportColorLut(_scene);
        BuildDynamicSkidPool();

        _race.CheckpointPassed += index =>
        {
            _respawnDistance = _track.Length * index / _race.CheckpointCount;
            _audio.PlayCheckpoint();
        };
        _race.LapCompleted += _ => _audio.PlayLap();
        _race.RaceFinished += _ => _audio.PlayFinish();

        Restart();
        ApplyTimeOfDay(TimeOfDay.Sunset);
        BakePaddockLightmap();
    }

    public Scene Scene => _scene;

    public Node CameraNode => _camera;

    public BikePhysics Bike => _bike;

    public RaceState Race => _race;

    public Track Track => _track;

    public GameAudio Audio => _audio;

    /// <summary>Total GPU-instanced procedural foliage, stones and valley pines placed.</summary>
    public int ProceduralInstanceCount => _world.ProceduralInstanceCount;

    /// <summary>Number of frustum-culled spatial chunk nodes holding all procedural instances.</summary>
    public int ProceduralChunkCount => _world.ProceduralChunkCount;

    /// <summary>Warm motorsport broadcast LUT (16³ strip) for <see cref="RendererOptions.ColorLut"/>.</summary>
    public Texture WarmRaceLut { get; }

    public CameraMode CameraView { get; set; } = CameraMode.Chase;

    public TimeOfDay Time { get; private set; } = TimeOfDay.Sunset;

    /// <summary>Speed in km/h, what the HUD shows.</summary>
    public float SpeedKph => MathF.Abs(_bike.Speed) * 3.6f;

    public bool Paused { get; set; }

    /// <summary>Puts bike, timers and camera back on the start line.</summary>
    public void Restart()
    {
        _bike.Reset(_track.StartPosition, _track.StartHeading);
        _race.Reset();
        _respawnDistance = 0f;
        _hasLastSkid = false;
        foreach (Node skid in _skidPool)
        {
            skid.Visible = false;
        }

        _cameraPosition = _bike.Position - (_bike.Forward * 8f) + new Vector3(0f, 3f, 0f);
        _cameraTarget = _bike.Position;
        _rig.Update(_bike, 1f / 60f, 0.0);
        _camera.Position = _cameraPosition;
        _camera.LookAt(_bike.Position + (_bike.Forward * 4f) + new Vector3(0f, 1.1f, 0f));
    }

    /// <summary>Drops the bike back on the circuit at the last checkpoint taken.</summary>
    public void Respawn()
    {
        Vector3 position = _track.PositionAt(_respawnDistance);
        Vector3 tangent = _track.TangentAt(_respawnDistance);
        _bike.Reset(position, MathF.Atan2(tangent.X, tangent.Z));
        _hasLastSkid = false;
    }

    /// <summary>Volumetric lighting/fog tuning matched to the current time of day.</summary>
    public (Vector3 Color, float Density, float Anisotropy, float Intensity) GetVolumetricSettings() => Time switch
    {
        TimeOfDay.Morning => (new Vector3(1.0f, 0.84f, 0.64f), 0.011f, 0.70f, 0.72f),
        TimeOfDay.Sunset => (new Vector3(1.0f, 0.60f, 0.28f), 0.011f, 0.74f, 0.68f),
        TimeOfDay.Night => (new Vector3(0.32f, 0.44f, 0.68f), 0.016f, 0.55f, 0.60f),
        _ => (new Vector3(0.86f, 0.92f, 1.0f), 0.008f, 0.60f, 0.55f),
    };

    public void ApplyTimeOfDay(TimeOfDay time)
    {
        Time = time;
        (Vector3 direction, Vector3 color, float intensity, Vector3 ambient, float ambientIntensity, Vector4 background, float fog, float skyIntensity, float skyHaze, float skyClouds) = time switch
        {
            TimeOfDay.Morning => (
                new Vector3(-0.72f, -0.34f, 0.44f), new Vector3(1f, 0.84f, 0.64f), 2.9f,
                new Vector3(0.55f, 0.62f, 0.78f), 0.22f, new Vector4(0.52f, 0.60f, 0.72f, 1f), 0.0038f,
                1.00f, 0.38f, 0.35f),
            TimeOfDay.Sunset => (
                new Vector3(-0.74f, -0.31f, 0.52f), new Vector3(1f, 0.60f, 0.32f), 3.1f,
                new Vector3(0.46f, 0.36f, 0.32f), 0.22f, new Vector4(0.36f, 0.23f, 0.18f, 1f), 0.0040f,
                0.95f, 0.46f, 0.44f),
            TimeOfDay.Night => (
                new Vector3(-0.3f, 0.25f, 0.4f), new Vector3(0.36f, 0.46f, 0.75f), 0.42f,
                new Vector3(0.14f, 0.19f, 0.32f), 0.14f, new Vector4(0.015f, 0.02f, 0.045f, 1f), 0.009f,
                0.75f, 0.22f, 0.25f),
            _ => (
                new Vector3(-0.45f, -0.82f, -0.35f), new Vector3(1f, 0.97f, 0.92f), 3.6f,
                new Vector3(0.52f, 0.60f, 0.76f), 0.22f, new Vector4(0.45f, 0.58f, 0.78f, 1f), 0.0028f,
                1.15f, 0.25f, 0.38f),
        };

        _sun.Light = _sun.Light is { } light
            ? light with { Color = color, Intensity = intensity, CastShadow = time != TimeOfDay.Night }
            : null;
        Vector3 lightDir = time == TimeOfDay.Night
            ? Vector3.Normalize(new Vector3(-0.3f, -0.85f, 0.4f))
            : Vector3.Normalize(direction);
        _sun.Position = -lightDir * 60f;
        _sun.LookAt(Vector3.Zero);
        _fill.Light = _fill.Light is { } fill
            ? fill with { Intensity = time == TimeOfDay.Night ? 0.25f : 0.65f }
            : null;

        Vector3 towardsSun = Vector3.Normalize(-direction);
        _scene.Environment = _scene.Environment with
        {
            Background = background,
            AmbientColor = ambient,
            AmbientIntensity = ambientIntensity,
            FogColor = new Vector3(background.X, background.Y, background.Z) * 1.05f,
            FogDensity = fog,
            Sky = SkyMode.Procedural,
            SunDirection = towardsSun,
            SkyIntensity = skyIntensity,
            SkyHaze = skyHaze,
            SkyClouds = skyClouds,
        };

        bool lightsOn = time is TimeOfDay.Night or TimeOfDay.Sunset;
        foreach (Node lamp in _world.NightLights)
        {
            lamp.Light = lamp.Light is { } spot ? spot with { Enabled = lightsOn } : null;
        }

        _rig.SetHeadlight(lightsOn);
        BakeReflectionAndLightProbes();
    }

    private void BakePaddockLightmap()
    {
        if (_world.PaddockWallNode is not { } wall || _world.PaddockWallMaterial is not { } wallMat)
        {
            return;
        }

        try
        {
            Texture baked = _scene.BakeLightmap(wall, LightmapOptions.Default with
            {
                Width = 64,
                Height = 64,
                Samples = 12,
                Bounces = 1,
                DirectLighting = true,
                AmbientOcclusion = true,
                AoDistance = 3.5f,
                ShadowSoftness = 0.05f,
                DilationPixels = 4,
                Hdr = true,
            });
            _bakedWallLightmap?.Destroy();
            _bakedWallLightmap = baked;
            wallMat.Update(o => o with
            {
                LightmapMap = baked,
                LightmapIntensity = 1.2f,
            });
        }
        catch (ThreeNetException)
        {
        }
    }

    /// <summary>
    /// Captures a 6-face local reflection probe cubemap + spherical-harmonic
    /// light probe over the start/finish paddock so SSR misses, wet puddles
    /// and chrome surfaces pick up the local arch, tents and HDR sky.
    /// </summary>
    private void BakeReflectionAndLightProbes()
    {
        if (_world.StartReflectionProbe is not { } probeNode || probeNode.ReflectionProbe is not { } probe)
        {
            return;
        }

        const int faceSize = 64;
        try
        {
            using Renderer baker = Renderer.CreateOffscreen(RendererOptions.Default with
            {
                Width = faceSize,
                Height = faceSize,
                MsaaSamples = 1,
                Shadows = false,
                Bloom = false,
                ToneMapping = ToneMapping.Aces,
                Exposure = 1.05f,
            });

            // Clear probe + env map during capture so we do not sample stale reflections.
            probeNode.ReflectionProbe = probe with { Enabled = false };
            _scene.Environment = _scene.Environment with { EnvironmentMap = null, EnvironmentIntensity = 0f };

            Vector3 pos = probeNode.Position;
            Node cam = _scene.AddCamera(
                ThreeNet.Camera.Perspective(MathF.PI * 0.5f, 0.25f, 350f),
                pos,
                makeActive: false);

            (Vector3 Dir, Vector3 Up)[] facesDef =
            [
                (Vector3.UnitX, -Vector3.UnitY),
                (-Vector3.UnitX, -Vector3.UnitY),
                (Vector3.UnitY, Vector3.UnitZ),
                (-Vector3.UnitY, -Vector3.UnitZ),
                (Vector3.UnitZ, -Vector3.UnitY),
                (-Vector3.UnitZ, -Vector3.UnitY),
            ];

            byte[][] faces = new byte[6][];
            for (int i = 0; i < 6; i++)
            {
                cam.LookAt(pos + facesDef[i].Dir, facesDef[i].Up);
                baker.Render(_scene, cam);
                faces[i] = baker.ReadPixels();
            }

            cam.Remove();

            Texture cube = _scene.CreateCubeTexture(
                faceSize,
                faces[0], faces[1], faces[2], faces[3], faces[4], faces[5],
                TextureFormat.Rgba8UnormSrgb);
            cube.SetSampler(WrapMode.ClampToEdge, WrapMode.ClampToEdge, linearFilter: true, mipmaps: true, anisotropy: 4);

            _bakedProbeCube?.Destroy();
            _bakedProbeCube = cube;

            probeNode.ReflectionProbe = probe with
            {
                Texture = cube,
                Enabled = true,
            };
            _scene.Environment = _scene.Environment with
            {
                EnvironmentMap = cube,
                EnvironmentIntensity = Time == TimeOfDay.Night ? 0.35f : 0.72f,
            };

            LightProbe sh = baker.BakeLightProbe(_scene, pos);
            _scene.LightProbe = sh;
            _scene.LightProbeIntensity = Time == TimeOfDay.Night ? 0.25f : 0.55f;
        }
        catch (ThreeNetException)
        {
            probeNode.ReflectionProbe = probe with { Enabled = true };
        }
    }

    private void BuildDynamicSkidPool()
    {
        if (_world.SkidDecalTexture is not { } skidTex)
        {
            return;
        }

        const int poolSize = 24;
        for (int i = 0; i < poolSize; i++)
        {
            Node decal = _scene.AddDecal(
                Decal.Default with
                {
                    BaseColor = new Vector4(0.16f, 0.11f, 0.08f, 0.85f),
                    BaseColorMap = skidTex,
                    Opacity = 0.78f,
                    Roughness = 0.94f,
                    FadeAngle = 0.25f,
                    Size = new Vector3(0.75f, 0.55f, 1.55f),
                },
                Vector3.Zero,
                name: $"live-skid-{i}");
            decal.Visible = false;
            _skidPool.Add(decal);
        }
    }

    private void StampLiveSkidDecal()
    {
        if (_skidPool.Count == 0 || !_bike.Grounded)
        {
            return;
        }

        bool drifting = _bike.Slide > 0.28f || _bike.LandingImpact > 0.2f || (MathF.Abs(_bike.Speed) > 12f && _bike.DirtWeight > 0.55f);
        if (!drifting)
        {
            return;
        }

        Vector3 rear = _bike.Position - (_bike.Forward * 0.78f);
        if (_hasLastSkid && Vector3.DistanceSquared(rear, _lastSkidPos) < 1.35f * 1.35f)
        {
            return;
        }

        GroundSample g = _terrain.Sample(rear.X, rear.Z);
        Node decal = _skidPool[_skidCursor];
        _skidCursor = (_skidCursor + 1) % _skidPool.Count;
        decal.Position = new Vector3(rear.X, g.Height + 0.04f, rear.Z);
        decal.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _bike.Yaw)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
        decal.Visible = true;
        _lastSkidPos = rear;
        _hasLastSkid = true;
    }

    /// <summary>Builds a 16³ warm motorsport colour-grading LUT (golden highlights, cool shadows, punchy S-curve).</summary>
    private static Texture CreateMotorsportColorLut(Scene scene)
    {
        const int size = 16;
        int width = size * size;
        byte[] pixels = new byte[width * size * 4];
        float last = size - 1;
        for (int b = 0; b < size; b++)
        {
            float fb = b / last;
            for (int g = 0; g < size; g++)
            {
                float fg = g / last;
                int row = g * width;
                for (int r = 0; r < size; r++)
                {
                    float fr = r / last;
                    // Gentle S-curve contrast + warm sunset gold highlights + cool slate shadows.
                    float luma = (0.2126f * fr) + (0.7152f * fg) + (0.0722f * fb);
                    float shadowMask = MathF.Pow(1f - luma, 2f);
                    float highlightMask = MathF.Pow(luma, 1.6f);

                    float cr = ApplyFilmCurve(fr) + (0.045f * highlightMask) - (0.015f * shadowMask);
                    float cg = ApplyFilmCurve(fg) + (0.018f * highlightMask) + (0.005f * shadowMask);
                    float cb = ApplyFilmCurve(fb) - (0.028f * highlightMask) + (0.032f * shadowMask);

                    int i = (row + (b * size) + r) * 4;
                    pixels[i] = (byte)Math.Clamp((int)MathF.Round(cr * 255f), 0, 255);
                    pixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(cg * 255f), 0, 255);
                    pixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(cb * 255f), 0, 255);
                    pixels[i + 3] = 255;
                }
            }
        }

        Texture lut = scene.CreateTexture(width, size, pixels, TextureFormat.Rgba8Unorm);
        lut.SetSampler(WrapMode.ClampToEdge, WrapMode.ClampToEdge, linearFilter: true, mipmaps: false);
        return lut;
    }

    private static float ApplyFilmCurve(float x)
    {
        // Mild S-curve pivoting at mid-grey.
        float smooth = x * x * (3f - (2f * x));
        return float.Lerp(x, smooth, 0.24f);
    }

    /// <summary>Advances physics, animation, effects, audio and the camera.</summary>
    public void Update(float dt, in RiderInput input, double totalSeconds)
    {
        if (Paused)
        {
            UpdateCamera(dt, totalSeconds, idle: true);
            return;
        }

        _bike.Update(dt, input);
        _rig.Update(_bike, dt, totalSeconds);

        (float lateral, float lapDistance, _) = _terrain.NearestTrackPoint(_bike.Position.X, _bike.Position.Z);
        _race.Update(dt, lapDistance, MathF.Abs(lateral));

        EmitDust(dt);
        StampLiveSkidDecal();
        _dust.Update(dt, _cameraPosition);
        _audio.Update(_bike);

        if (_bike.LandingImpact > 0.1f)
        {
            _shake = MathF.Max(_shake, _bike.LandingImpact);
            _dust.Spawn(_bike.Position - new Vector3(0f, 0.35f, 0f), Vector3.Zero, 10, 1.6f, 1.3f);
        }

        UpdateCamera(dt, totalSeconds, idle: false);
    }

    private void EmitDust(float dt)
    {
        if (!_bike.Grounded || MathF.Abs(_bike.Speed) < 3f)
        {
            return;
        }

        _dustTimer -= dt;
        if (_dustTimer > 0f)
        {
            return;
        }

        // Roost comes off the rear wheel, thicker on dirt and while sliding.
        float rate = 0.02f + (0.05f * (1f - Math.Clamp(MathF.Abs(_bike.Speed) / 20f, 0f, 1f)));
        _dustTimer = rate;
        Vector3 rear = _bike.Position - (_bike.Forward * 0.9f) - new Vector3(0f, 0.3f, 0f);
        Vector3 kick = (-_bike.Forward * MathF.Abs(_bike.Speed) * 0.25f) + new Vector3(0f, 1.2f, 0f);
        int count = 1 + (int)(_bike.Slide * 3f) + (_bike.DirtWeight > 0.5f ? 1 : 0);
        _dust.Spawn(rear, kick, count, 0.9f + (_bike.Slide * 0.8f), 0.9f);
    }

    private void UpdateCamera(float dt, double totalSeconds, bool idle)
    {
        Vector3 bikePosition = _bike.Position;
        Vector3 forward = _bike.Forward;
        _shake = MathF.Max(0f, _shake - (dt * 2.2f));

        Vector3 desired;
        Vector3 target;
        switch (CameraView)
        {
            case CameraMode.Cockpit:
                desired = bikePosition + (forward * 0.35f) + new Vector3(0f, 1.05f, 0f);
                target = desired + (forward * 6f) - new Vector3(0f, 0.6f, 0f);
                _cameraPosition = desired;
                break;

            case CameraMode.Cinematic:
                // Slow orbit around the rider, useful for screenshots.
                float angle = (float)totalSeconds * 0.35f;
                desired = bikePosition + new Vector3(MathF.Cos(angle) * 9f, 4.5f, MathF.Sin(angle) * 9f);
                target = bikePosition + new Vector3(0f, 0.9f, 0f);
                _cameraPosition = Vector3.Lerp(_cameraPosition, desired, 1f - MathF.Exp(-4f * dt));
                break;

            case CameraMode.PondShowcase:
                // Low scenic vantage across the calm mirror pond showing planar reflections of the
                // start arch, pit wall, pine crowns & golden sky plus procedural shoreline foliage.
                Vector2 pc = _terrain.PondCenter;
                Vector2 along = _terrain.PondAxisAlong;
                Vector2 across = _terrain.PondAxisAcross;
                Vector2 camXZ = pc - (along * 12.2f) + (across * 2.2f);
                float camGround = _terrain.HeightAt(camXZ.X, camXZ.Y);
                desired = new Vector3(camXZ.X, MathF.Max(camGround + 1.4f, _terrain.PondWaterLevel + 2.15f), camXZ.Y);
                Vector2 lookXZ = pc + (along * 5.0f) - (across * 1.2f);
                target = new Vector3(lookXZ.X, _terrain.PondWaterLevel + 1.5f, lookXZ.Y);
                _cameraPosition = desired;
                _cameraTarget = target;
                break;

            default:
                // Chase camera: pulled back with speed, damped, and never below the ground.
                float distance = 6.4f + (MathF.Abs(_bike.Speed) * 0.12f);
                float height = 2.6f + (idle ? 0.6f : 0f);
                desired = bikePosition - (forward * distance) + new Vector3(0f, height, 0f);
                float ground = _terrain.HeightAt(desired.X, desired.Z) + 1.2f;
                desired.Y = MathF.Max(desired.Y, ground);
                _cameraPosition = Vector3.Lerp(_cameraPosition, desired, 1f - MathF.Exp(-7f * dt));
                target = bikePosition + (forward * 4f) + new Vector3(0f, 1.1f, 0f);
                break;
        }

        _cameraTarget = Vector3.Lerp(_cameraTarget, target, 1f - MathF.Exp(-10f * dt));

        if (_shake > 0.01f)
        {
            float amount = _shake * 0.25f;
            _cameraPosition += new Vector3(
                MathF.Sin((float)totalSeconds * 47f) * amount,
                MathF.Sin((float)totalSeconds * 61f) * amount,
                MathF.Cos((float)totalSeconds * 53f) * amount);
        }

        _camera.Position = _cameraPosition;
        _camera.LookAt(_cameraTarget);

        // A touch of extra field of view at speed sells the pace.
        float fov = (CameraView == CameraMode.Cockpit ? 78f : 68f) + (Math.Clamp(MathF.Abs(_bike.Speed) / 32f, 0f, 1f) * 10f);
        _camera.Camera = ThreeNet.Camera.Perspective(fov * (MathF.PI / 180f), 0.2f, 600f);
    }

    /// <summary>Points of the centreline in world space, for the mini map.</summary>
    public IReadOnlyList<Vector3> TrackOutline => _track.Samples;

    public void Dispose()
    {
        _audio.Dispose();
        _scene.Dispose();
    }
}
