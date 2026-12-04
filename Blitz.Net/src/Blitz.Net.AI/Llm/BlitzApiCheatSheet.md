# Blitz.Net API cheat-sheet (for code generation)
Blitz.Net is a 2D engine for .NET 10. Software renderer into a Framebuffer; hosts (Avalonia, Blazor, headless) call `game.Tick(dt)`.
Vectors are System.Numerics.Vector2 / Matrix3x2. Y grows downward. Angles in radians. Native-AOT safe: no reflection.

## Namespaces
using Blitz.Net; using Blitz.Net.Mathematics; using Blitz.Net.Graphics; using Blitz.Net.Input; using Blitz.Net.Scene;
using Blitz.Net.Ecs; using Blitz.Net.Particles; using Blitz.Net.Navigation; using System.Numerics;

## Game (Blitz.Net)
public abstract class Game { protected Game(GameSettings? settings = null);
  GameSettings Settings; Texture2D Framebuffer; SpriteBatch Batch; InputState Input; Camera2D Camera; AssetManager Assets;
  SceneTree? Scene {get;set;}; int Width, Height; bool Paused; float TimeScale; double TotalTime; long FrameCount;
  protected virtual void Initialize(); protected virtual void Update(in GameTime t); protected virtual void FixedUpdate(in GameTime t);
  protected virtual void Draw(in GameTime t) /* default: Framebuffer.Clear(Settings.ClearColor); Scene?.Draw(this, t) */;
  protected void DrawDebugOverlay(); void Tick(double seconds); void RunHeadless(int frames, double frameSeconds = 1.0/60);
  void SaveScreenshot(string pngPath); void Exit(); }
public sealed record GameSettings { string Title; int Width = 640; int Height = 360; int FixedUpdateHz = 60; Color ClearColor; bool IntegerScaling; }
public readonly record struct GameTime(float Delta, double Total, long Frame, float Alpha = 0f);

## Drawing (Blitz.Net.Graphics)
SpriteBatch: Begin(Texture2D target, Matrix3x2? transform = null, BlendMode blend = BlendMode.Alpha); End();
  Draw(Texture2D tex, Vector2 pos, Color c); Draw(TextureRegion r, Vector2 pos, Color c, float rotation, Vector2 origin, float scale, ...);
  FillRect(Rect r, Color c); DrawRect(Rect r, Color c, float thickness = 1); DrawLine(Vector2 a, Vector2 b, Color c, float thickness = 1);
  FillCircle(Vector2 center, float radius, Color c); DrawCircle(Vector2 center, float radius, Color c, float thickness = 1);
  FillTriangle(a, b, c, Color); DrawString(ReadOnlySpan<char> text, Vector2 pos, Color c, float scale = 1); // BitmapFont.Default
Typical Draw override: Framebuffer.Clear(Color.Black); Batch.Begin(Framebuffer, Camera.GetViewMatrix()); ...; Batch.End();
Texture2D(int w, int h); Texture2D.LoadPng(path); Clear(Color); SetPixel(x, y, Color). TextureRegion(Texture2D tex, RectI src) (implicit from Texture2D).
TextureFactory: Solid(w,h,color), Circle(size,color), SoftCircle(size), RoundedRect(w,h,radius,fill), Checkerboard(w,h,cell,a,b), VerticalGradient(w,h,top,bottom).
Camera2D: Position, Zoom, Rotation, GetViewMatrix(), ScreenToWorld(v), WorldToScreen(v), Follow(target, dt, smoothing = 8), Shake(strength, duration), Limits.

## Math (Blitz.Net.Mathematics)
Color(byte r, byte g, byte b, byte a = 255); Color.FromHex("#ff8800"); Color.FromHsv(h,s,v); color.WithAlpha(0.5f); Color.Lerp(a,b,t);
  Color.White/Black/Red/Green/Blue/Yellow/Orange/Purple/Cyan/Gray/DarkGray/CornflowerBlue/Blitz/Transparent.
Rect(x, y, w, h) (Left/Top/Right/Bottom/Center/Contains/Intersects); RectI(x, y, w, h).
MathB: Lerp, InverseLerp, Remap, Approach, Damp, WrapAngle, FromAngle(rad, len), Angle(v), Rotate(v, rad), ClampLength(v, max), Tau, Deg2Rad.
FastRandom (struct, deterministic): new FastRandom(seed); NextFloat(); NextFloat(min,max); Next(min,max); Next(max); NextBool(chance); NextUnitVector(); NextInCircle(r).

## Input (Blitz.Net.Input)
Input.IsDown(Keys.Space) / IsPressed / IsReleased; Input.IsDown(MouseButton.Left); Input.MousePosition (framebuffer px); Input.WheelDelta;
Actions (default map: left,right,up,down,jump,action,accept,cancel,pause): Input.IsActionPressed("jump"); Input.MoveVector() -> Vector2;
Input.Axis("left","right"); Input.Map.Bind("fire", Keys.J, MouseButton.Left, GamepadButton.X). Keys: A..Z, D0..D9, Space, Enter, Escape, Left, Right, Up, Down, LeftShift...

## Scene tree (Blitz.Net.Scene)
Node(string? name): AddChild<T>(T child) returns child; RemoveChild; QueueFree(); GetNode<T>("path"); FindChild<T>(name); AddToGroup("enemies"); IsInGroup; Tree; Parent; Children.
  Overrides: protected virtual void OnReady(); OnUpdate(in GameTime t); OnFixedUpdate(in GameTime t); OnEnterTree(); OnExitTree().
Node2D : Node: Position, Rotation, Scale, GlobalPosition, GlobalTransform, ZIndex, Visible, Modulate; Translate(v); LookAt(p); public virtual void Draw(SpriteBatch batch) (draw in LOCAL space, batch already transformed); virtual Rect? GetBounds().
Built-ins: Sprite2D(TextureRegion) { Centered, FlipH, Offset }; ColorRect { Size, Color }; Label(text) { Color, FontScale }; Timer(waitTime, oneShot) { event Timeout; Start(); Stop() };
  CameraFollow2D { Smoothing, Zoom }; ParticleSystem2D(new ParticleEmitterSettings { Rate, Speed, Lifetime, StartColor, EndColor, Shape }) { Emitting; Burst(count, at?) } (presets: ParticleEmitterSettings.Smoke()/Sparks()/Rain(width)/Magic()).
SceneTree(Node root): Root, World (ECS), Systems, FixedSystems, GetNodesInGroup("g"), CallGroup("g", n => ...), ChangeScene(newRoot), Paused.
Use in Game.Initialize(): Scene = new SceneTree(root); the default Draw renders it through Camera.

## ECS (Blitz.Net.Ecs)
World: CreateEntity(); CreateEntity(in c1, in c2); Add<T>(e, in c); ref T Get<T>(e); Has<T>(e); Remove<T>(e); Destroy(e);
  ForEach<T1,T2>((Entity e, ref T1 a, ref T2 b) => ...); ParallelForEach<T1,T2>(...); Query<T1,T2>() (foreach entity); SetResource/GetResource<T>().
Components are structs. Systems: class MoveSystem : SystemBase { public MoveSystem(){ Reads<Velocity>(); Writes<Position>(); } public override void Update(World w, in GameTime t) {...} }
  scene.Systems.Add(new MoveSystem()) — systems with non-conflicting Reads/Writes run in parallel.

## Navigation
NavGrid(int w, int h, byte defaultCost = 1) { CellSize; SetBlocked(x,y); SetCost(x,y,cost); WorldToCell(v); CellToWorld(cell) } ; GridPoint(x,y).
Blitz.Net.AI.Navigation: new AStarPathfinder().FindPath(grid, start, goal, List<GridPoint> path); FlowField(grid).Compute(goal) then GetDirection(cell); PathSmoother.Smooth(grid, path, output).

## AI (Blitz.Net.AI)
Behavior trees: new BehaviorTreeBuilder().Selector().Sequence().Condition("near", c => ...).Do("attack", c => NodeStatus.Success).End().Wait(1).End().Build(); tree.CreateInstance(agent).Tick(dt).
StateMachine<TEnum>(initial): Configure(state).OnEnter(..).OnUpdate(dt => ..).Transition(target, () => cond); Update(dt).
Steering.Seek/Flee/Arrive/Wander/Pursue/Evade(...) return forces; SteeringAgent.Integrate(force, dt); FlockSimulation(count).Step(dt).
Procedural: CellularAutomataCaves.Generate(w,h,seed), BspDungeon.Generate(w,h,seed).Grid, DrunkardWalk.Generate(...), PoissonDisk.Sample(w,h,r,seed), new PerlinNoise(seed).Sample(x,y), FractalNoise.Fbm(noise,x,y); TileGrid with Tiles.Wall/Floor/Spawn/Exit, ToNavGrid().

## Minimal example
public sealed class MyGame : Game {
  Vector2 _pos = new(320, 180);
  public MyGame() : base(new GameSettings { Title = "Demo", Width = 640, Height = 360 }) { }
  protected override void Update(in GameTime t) { _pos += Input.MoveVector() * 120f * t.Delta; }
  protected override void Draw(in GameTime t) { Framebuffer.Clear(Color.DarkGray); Batch.Begin(Framebuffer); Batch.FillCircle(_pos, 12, Color.Blitz); Batch.DrawString("Hello Blitz", new(8, 8), Color.White); Batch.End(); }
}
