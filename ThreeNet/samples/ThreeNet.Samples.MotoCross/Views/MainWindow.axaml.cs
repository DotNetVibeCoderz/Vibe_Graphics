using System.Numerics;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using MotoCross.Game;
using ThreeNet;
using ThreeNet.Avalonia;
using AvaloniaPoint = Avalonia.Point;
using Key = Avalonia.Input.Key;

namespace MotoCross.Views;

public partial class MainWindow : Window
{
    private readonly GameWorld _game = new();
    private readonly HashSet<Key> _keys = [];
    private readonly Gamepads _pads = new();
    private readonly Polyline _mapTrack = new() { Stroke = new SolidColorBrush(Color.FromRgb(0x6B, 0x51, 0x36)), StrokeThickness = 5 };
    private readonly Ellipse _mapBike = new() { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x18)) };
    private readonly Ellipse _mapCheckpoint = new() { Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromRgb(0x4F, 0xD1, 0xE5)) };
    private double _messageTimer;
    private double _countdown = 3.2;
    private double _statsTimer;
    private int _frames;
    private double _fps;
    private bool _syncingUi;

    public MainWindow()
    {
        InitializeComponent();

        Viewport.Scene = _game.Scene;
        Viewport.Camera = _game.CameraNode;
        Viewport.MaxFramesPerSecond = 90;
        Viewport.Frame += OnFrame;

        CameraBox.ItemsSource = new[] { "Chase cam", "Cockpit", "Cinematic", "Mirror pond" };
        TimeBox.ItemsSource = new[] { "Morning", "Noon", "Sunset", "Night" };
        PresetBox.ItemsSource = new[] { "Mobile (FSR 1.0)", "Balanced", "High (PCSS+Rays)", "Ultra (SSGI+RT)" };
        AaBox.ItemsSource = new[] { "MSAA 4x", "FXAA", "SMAA", "TAA" };
        UpscaleBox.ItemsSource = new[] { "Native 100%", "FSR 1.0 (75%)", "TAAU (75%)" };
        RtBox.ItemsSource = new[] { "Off", "Reflections", "Hybrid" };

        CameraBox.SelectionChanged += (_, _) => _game.CameraView = (CameraMode)Math.Max(0, CameraBox.SelectedIndex);
        TimeBox.SelectionChanged += (_, _) =>
        {
            _game.ApplyTimeOfDay((TimeOfDay)Math.Max(0, TimeBox.SelectedIndex));
            RefreshVolumetricForTime();
        };
        PresetBox.SelectionChanged += (_, _) => ApplyPreset((GraphicsPreset)Math.Max(0, PresetBox.SelectedIndex));
        GraphicsToggle.IsCheckedChanged += (_, _) => GraphicsPanel.IsVisible = GraphicsToggle.IsChecked == true;
        SoundToggle.IsCheckedChanged += (_, _) =>
        {
            _game.Audio.Muted = SoundToggle.IsChecked != true;
            SoundToggle.Content = _game.Audio.Muted ? "Sound: off" : "Sound: on";
        };
        RestartButton.Click += (_, _) => RestartRace();
        HelpButton.Click += (_, _) => ToggleHelp(true);
        CloseHelpButton.Click += (_, _) => ToggleHelp(false);

        PcssCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        VolumetricCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        SsgiCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        SsrCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        PlanarCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        OcclusionCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        LutCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        MotionBlurCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        DofCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        ChromaticCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        LensCheck.IsCheckedChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        AaBox.SelectionChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        UpscaleBox.SelectionChanged += (_, _) => ApplyCustomGraphicsFromPanel();
        RtBox.SelectionChanged += (_, _) => ApplyCustomGraphicsFromPanel();

        ApplyPreset(GraphicsPreset.High);

        if (_game.Audio.Unavailable is { } reason)
        {
            AudioNote.IsVisible = true;
            AudioNote.Text = $"Sound is off: {reason}.";
            SoundToggle.IsChecked = false;
            SoundToggle.Content = "Sound: n/a";
            SoundToggle.IsEnabled = false;
        }

        BuildMiniMap();
        ToggleHelp(true);
        Opened += (_, _) => Viewport.Focus();
        // Releasing every key avoids a stuck throttle when the window loses focus.
        Deactivated += (_, _) => _keys.Clear();
        Closed += (_, _) =>
        {
            _game.Dispose();
            _pads.Dispose();
        };
    }

    private void ApplyPreset(GraphicsPreset preset)
    {
        RendererOptions opts = GraphicsPresets.Create(preset, _game, bgraOutput: true);
        Viewport.RendererOptions = opts;
        // When ThreeNet's internal smart upscaler (FSR 1.0 / TAAU) is active, keep
        // the Avalonia host scale at 1.0 so the upscaler writes full native pixels.
        Viewport.RenderScale = opts.Upscaling != UpscalingMode.Off
            ? 1.0
            : preset == GraphicsPreset.Ultra ? 0.85 : 0.9;
        SyncControlsFromOptions(opts);
    }

    private void RefreshVolumetricForTime()
    {
        (Vector3 color, float density, float aniso, float intensity) = _game.GetVolumetricSettings();
        Viewport.RendererOptions = Viewport.RendererOptions with
        {
            VolumetricFogColor = color,
            VolumetricFogDensity = density,
            VolumetricFogAnisotropy = aniso,
            VolumetricFogIntensity = intensity,
        };
    }

    private void SyncControlsFromOptions(in RendererOptions o)
    {
        _syncingUi = true;
        try
        {
            PcssCheck.IsChecked = o.ShadowPcss;
            VolumetricCheck.IsChecked = o.VolumetricFog;
            SsgiCheck.IsChecked = o.Ssgi;
            SsrCheck.IsChecked = o.Ssr;
            PlanarCheck.IsChecked = o.PlanarReflections;
            OcclusionCheck.IsChecked = o.OcclusionCulling;
            LutCheck.IsChecked = o.ColorLut is not null && o.ColorLutStrength > 0.01f;
            MotionBlurCheck.IsChecked = o.MotionBlur;
            DofCheck.IsChecked = o.DepthOfField;
            ChromaticCheck.IsChecked = o.ChromaticAberration > 0.0001f;
            LensCheck.IsChecked = o.Vignette > 0.01f || o.Grain > 0.001f;
            AaBox.SelectedIndex = o.Taa ? 3 : o.Smaa ? 2 : o.Fxaa ? 1 : 0;
            UpscaleBox.SelectedIndex = o.Upscaling switch
            {
                UpscalingMode.Fsr1 => 1,
                UpscalingMode.Temporal => 2,
                _ => 0,
            };
            RtBox.SelectedIndex = o.RayTracing switch
            {
                RayTracingMode.Reflections => 1,
                RayTracingMode.Hybrid => 2,
                _ => 0,
            };
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void ApplyCustomGraphicsFromPanel()
    {
        if (_syncingUi)
        {
            return;
        }

        int aa = Math.Max(0, AaBox.SelectedIndex);
        int up = Math.Max(0, UpscaleBox.SelectedIndex);
        int rt = Math.Max(0, RtBox.SelectedIndex);
        UpscalingMode upscaling = up switch
        {
            1 => UpscalingMode.Fsr1,
            2 => UpscalingMode.Temporal,
            _ => UpscalingMode.Off,
        };
        RayTracingMode rayTracing = rt switch
        {
            1 => RayTracingMode.Reflections,
            2 => RayTracingMode.Hybrid,
            _ => RayTracingMode.Off,
        };

        bool useLut = LutCheck.IsChecked == true;
        bool useLens = LensCheck.IsChecked == true;
        bool useChromatic = ChromaticCheck.IsChecked == true;

        Viewport.RendererOptions = Viewport.RendererOptions with
        {
            ShadowPcss = PcssCheck.IsChecked == true,
            VolumetricFog = VolumetricCheck.IsChecked == true,
            Ssgi = SsgiCheck.IsChecked == true,
            Ssr = SsrCheck.IsChecked == true,
            PlanarReflections = PlanarCheck.IsChecked == true,
            OcclusionCulling = OcclusionCheck.IsChecked == true,
            ColorLut = useLut ? _game.WarmRaceLut : null,
            ColorLutStrength = useLut ? 0.72f : 0f,
            MotionBlur = MotionBlurCheck.IsChecked == true,
            DepthOfField = DofCheck.IsChecked == true,
            ChromaticAberration = useChromatic ? 0.002f : 0f,
            Vignette = useLens ? 0.18f : 0f,
            Grain = useLens ? 0.015f : 0f,
            MsaaSamples = aa == 0 && upscaling == UpscalingMode.Off ? 4 : 1,
            Fxaa = aa == 1,
            Smaa = aa == 2,
            Taa = aa == 3 && upscaling != UpscalingMode.Temporal,
            Upscaling = upscaling,
            RenderScale = upscaling == UpscalingMode.Off ? 1f : 0.75f,
            UpscaleSharpness = 0.5f,
            RayTracing = rayTracing,
        };
        Viewport.RenderScale = upscaling != UpscalingMode.Off ? 1.0 : 0.9;
    }

    private void RestartRace()
    {
        _game.Restart();
        _countdown = 3.2;
        Viewport.Focus();
    }

    private void ToggleHelp(bool visible)
    {
        HelpOverlay.IsVisible = visible;
        _game.Paused = visible;
        if (!visible)
        {
            Viewport.Focus();
        }
    }

    private void OnFrame(object? sender, FrameEventArgs e)
    {
        float dt = MathF.Min(e.DeltaSeconds, 0.05f);

        // The countdown holds the rider on the line for the first few seconds.
        bool racing = _countdown <= 0;
        if (!racing && !_game.Paused)
        {
            _countdown -= dt;
        }

        _pads.Update();
        HandlePadButtons();
        RiderInput input = ReadInput(racing);
        _game.Update(dt, input, e.TotalSeconds);
        UpdateHud(dt);

        // Frame rate and renderer counters, refreshed twice a second.
        _frames++;
        _statsTimer += dt;
        if (_statsTimer >= 0.5)
        {
            _fps = _frames / _statsTimer;
            _frames = 0;
            _statsTimer = 0;
            FrameStats stats = Viewport.Stats;
            StatsText.Text = $"{_fps:0} fps · {stats.DrawCalls} draws · {stats.Triangles / 1000} k tris · {stats.CulledNodes} culled · {stats.ShadowLayers} shadows";
        }
    }

    private RiderInput ReadInput(bool racing)
    {
        if (!racing || _game.Paused)
        {
            return default;
        }

        float throttle = (_keys.Contains(Key.W) || _keys.Contains(Key.Up)) ? 1f : 0f;
        float brake = (_keys.Contains(Key.S) || _keys.Contains(Key.Down)) ? 1f : 0f;
        // Positive steer is a left turn.
        float steer = (_keys.Contains(Key.A) ? 1f : 0f) - (_keys.Contains(Key.D) ? 1f : 0f);
        float lean = (_keys.Contains(Key.Left) ? 1f : 0f) - (_keys.Contains(Key.Right) ? 1f : 0f);
        bool hop = _keys.Contains(Key.Space);

        // Gamepad: triggers for throttle and brake, left stick steers, right stick leans, A hops.
        if (_pads.Connected is [var pad, ..])
        {
            throttle = MathF.Max(throttle, pad.RightTrigger);
            brake = MathF.Max(brake, pad.LeftTrigger);
            steer = Math.Clamp(steer - pad.LeftStick.X, -1f, 1f);
            lean = Math.Clamp(lean - pad.RightStick.X, -1f, 1f);
            hop |= pad.IsDown(GamepadButton.A);
        }

        return new RiderInput(throttle, brake, steer, lean, hop);
    }

    private void HandlePadButtons()
    {
        if (_pads.Connected is not [var pad, ..])
        {
            return;
        }

        if (pad.WasPressed(GamepadButton.Y))
        {
            CameraBox.SelectedIndex = (CameraBox.SelectedIndex + 1) % 4;
        }

        if (pad.WasPressed(GamepadButton.X))
        {
            TimeBox.SelectedIndex = (TimeBox.SelectedIndex + 1) % 4;
        }

        if (pad.WasPressed(GamepadButton.Select))
        {
            _game.Respawn();
        }

        if (pad.WasPressed(GamepadButton.Start))
        {
            _game.Paused = !_game.Paused;
        }

        if (pad.WasPressed(GamepadButton.B))
        {
            RestartRace();
        }
    }

    private void UpdateHud(float dt)
    {
        SpeedText.Text = ((int)_game.SpeedKph).ToString();
        GearText.Text = _game.Bike.Gear.ToString();
        RevBar.Value = _game.Bike.Revs;

        RaceState race = _game.Race;
        LapText.Text = $"{race.Lap} / {race.TotalLaps}";
        LapBar.Value = race.LapProgress;
        LapTimeText.Text = RaceState.FormatTime(race.LapTime);
        BestLapText.Text = RaceState.FormatTime(race.BestLap);
        AirText.Text = $"{(_game.Bike.Grounded ? _game.Bike.BestAirTime : _game.Bike.AirTime):0.00} s";

        UpdateMiniMap();

        // Centre message: countdown, then off-track and finish notices.
        if (_countdown > 0)
        {
            CentreText.IsVisible = true;
            CentreText.Text = _countdown > 1f ? ((int)_countdown).ToString() : "GO!";
            return;
        }

        if (race.Finished)
        {
            CentreText.IsVisible = true;
            CentreText.Text = $"FINISH  {RaceState.FormatTime(race.TotalTime)}";
            return;
        }

        if (_game.Bike.OffTrack)
        {
            _messageTimer = 0.6;
            CentreText.IsVisible = true;
            CentreText.Text = "OFF TRACK";
            return;
        }

        _messageTimer -= dt;
        CentreText.IsVisible = _messageTimer > 0;
    }

    private void BuildMiniMap()
    {
        MiniMap.Children.Clear();
        Avalonia.Collections.AvaloniaList<AvaloniaPoint> points = [];
        foreach (Vector3 sample in _game.TrackOutline.Where((_, index) => index % 12 == 0))
        {
            points.Add(MapPoint(sample));
        }

        points.Add(points[0]);
        _mapTrack.Points = points;
        MiniMap.Children.Add(_mapTrack);
        MiniMap.Children.Add(_mapCheckpoint);
        MiniMap.Children.Add(_mapBike);
    }

    private void UpdateMiniMap()
    {
        AvaloniaPoint bike = MapPoint(_game.Bike.Position);
        Canvas.SetLeft(_mapBike, bike.X - (_mapBike.Width / 2));
        Canvas.SetTop(_mapBike, bike.Y - (_mapBike.Height / 2));

        AvaloniaPoint checkpoint = MapPoint(_game.Race.CheckpointPosition(_game.Race.NextCheckpoint));
        Canvas.SetLeft(_mapCheckpoint, checkpoint.X - (_mapCheckpoint.Width / 2));
        Canvas.SetTop(_mapCheckpoint, checkpoint.Y - (_mapCheckpoint.Height / 2));
    }

    /// <summary>World XZ to mini map pixels.</summary>
    private static AvaloniaPoint MapPoint(Vector3 world)
    {
        const float half = TerrainField.WorldSize * 0.5f;
        double x = ((world.X + half) / TerrainField.WorldSize * 160) + 10;
        double y = ((half - world.Z) / TerrainField.WorldSize * 160) + 10;
        return new AvaloniaPoint(x, y);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _keys.Add(e.Key);
        switch (e.Key)
        {
            case Key.C:
                CameraBox.SelectedIndex = (CameraBox.SelectedIndex + 1) % 4;
                break;
            case Key.T:
                TimeBox.SelectedIndex = (TimeBox.SelectedIndex + 1) % 4;
                break;
            case Key.G:
                GraphicsToggle.IsChecked = GraphicsToggle.IsChecked != true;
                break;
            case Key.R:
                RestartRace();
                break;
            case Key.Back:
                _game.Respawn();
                break;
            case Key.P:
                _game.Paused = !_game.Paused;
                break;
            case Key.H:
                ToggleHelp(!HelpOverlay.IsVisible);
                break;
            case Key.Escape:
                ToggleHelp(false);
                break;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        _keys.Remove(e.Key);
        base.OnKeyUp(e);
    }

}
