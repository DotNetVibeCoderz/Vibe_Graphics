# Extensions: physics, spatial audio, networking, XR / Ekstensi

![Physics and spatial audio](images/gallery-physics.png)

## Physics (`Scene.Physics`, Rapier)

Bodies and colliders attach to nodes. `Step(delta)` advances in fixed steps (default 1/60 s), writes
dynamic body poses to their nodes and moves kinematic bodies to where their nodes are.

```csharp
PhysicsWorld physics = scene.Physics;

Node ground = scene.CreateNode(name: "ground");
physics.AddCollider(ground, ColliderOptions.Box(new Vector3(50, 0.5f, 50)));           // static

Node crate = scene.AddMesh(box, wood);
crate.Position = new Vector3(0, 5, 0);
physics.Add(crate, RigidBodyOptions.Dynamic, ColliderOptions.Box(new Vector3(0.5f)) with { Friction = 0.7f });

physics.Contact += c => { if (c.Started && c.Involves(crate)) PlayThud(c.Other(crate)); };

// every frame
physics.Step(deltaSeconds);
```

| Feature | API |
|---|---|
| Body types | `RigidBodyOptions.Dynamic`, `Fixed`, `Kinematic` (+ damping, gravity scale, CCD, locked rotations, sleeping, initial velocity) |
| Shapes | `ColliderOptions.Box`, `Sphere`, `Capsule`, `Cylinder`, `TriangleMesh(geometry)`, `ConvexHull(geometry)`; offset/rotation, friction, restitution, density, sensors, collision groups (`Membership` / `Filter`) |
| Forces | `ApplyImpulse`, `AddForce`, `SetVelocity`, `GetVelocity`, `Teleport`, `IsSleeping` |
| Queries | `Raycast(origin, direction, maxDistance, exclude)` → `PhysicsHit` |
| Events | `Contact` event / `TakeContactEvents()` (started, stopped, sensor) |
| Joints | `AddJoint(JointType.Fixed / Ball / Hinge / Slider, a, b, anchorA, anchorB, axis)` |
| Characters | kinematic body + capsule, `MoveCharacter(node, desired, dt)` → applied movement and grounded flag (slides along walls, climbs slopes, auto-steps, snaps to ground); `ConfigureCharacters` |

Shapes use world units; triangle meshes and convex hulls take the node's world scale when created.
Removing a node removes its body on the next step.

## Spatial audio (`AudioEngine`)

```csharp
using AudioEngine audio = AudioEngine.Open();                  // default output device
AudioClip engineLoop = audio.LoadClip("sounds/engine.ogg");    // WAV, OGG Vorbis, MP3, FLAC
AudioClip beep = audio.CreateClip(samples, channels: 1, sampleRate: 48000);

SoundInstance engine = audio.Play(engineLoop, SoundOptions.On(carNode));   // follows the node, loops
audio.Play(beep, SoundOptions.At(new Vector3(3, 0, -2)) with { Pitch = 1.2f });
audio.Play(music, SoundOptions.Flat(gain: 0.4f, loop: true));

// every frame: listener on the camera, node sounds follow their nodes
audio.Update(scene, camera, deltaSeconds);
engine.Update(o => o with { Pitch = 0.6f + rpm / 9000f });
```

- Software mixer: equal power panning relative to the listener orientation, inverse distance attenuation
  (`MinDistance`, `MaxDistance`, `Rolloff`), Doppler from node / listener velocities (`DopplerFactor`,
  `SpeedOfSound`), distance air absorption, smoothed gain changes, soft clipping.
- `SoundInstance`: `IsPlaying`, `Time` (seek), `Options`, `Update`, `Stop`. One-shots release themselves.
- `AudioEngine.CreateOffline(sampleRate)` + `Render(span)` mixes without a device (tests, bouncing).

## Networking (`ThreeNet.Networking`)

A small UDP session: one host, any number of clients. The host relays client traffic.

```csharp
using NetworkSession host = NetworkSession.Host(port: 7777, name: "host");
using NetworkSession client = NetworkSession.Connect("192.168.1.10", 7777, name: "player 2");

host.Replicate(hostCar, networkId: 1, owned: true);        // the host moves this node
client.Replicate(remoteCar, networkId: 1, owned: false);   // the client shows it, interpolated

client.MessageReceived += m => Console.WriteLine($"{m.Sender.Name}: {Encoding.UTF8.GetString(m.Data)}");
host.Send(Encoding.UTF8.GetBytes("race starts"));          // reliable + ordered by default

// every frame on each peer
session.Update();
```

- Transform snapshots at `NetworkOptions.TickRate`, shown `InterpolationDelay` behind real time
  (position lerp, rotation slerp, snapping on teleports).
- Messages: reliable ordered (acks + resends, `RoundTripTime`) or unreliable; to everybody or one peer.
- Events: `Connected`, `PeerConnected`, `PeerDisconnected`, `MessageReceived`, `Closed` (connect timeout,
  host gone). Heartbeats and `Timeout` detect dropped peers.
- No encryption or NAT traversal: use it on LANs or behind your own relay.

## VR / AR (OpenXR)

- `XrRuntime.Probe()` opens the OpenXR loader dynamically and reports the runtime, the connected head
  mounted display, tracking capabilities and the recommended per-eye resolution.
- `Camera.OffAxis(left, right, up, down)` renders asymmetric frusta (OpenXR field of view convention).
- `StereoRig(scene, head, ipd, fov, focalDistance)` creates two eye cameras converging on a focal plane;
  `RenderSideBySide(renderer)` produces a side-by-side image for 3D displays and previews.

### Headset sessions (`XrSession`, 0.13)

`XrSession` renders a scene to a headset through OpenXR: Windows Mixed Reality and HoloLens 2 over
Holographic Remoting, SteamVR, Meta Link, Monado.

```csharp
using Scene scene = new();
Node rig = scene.CreateNode(name: "xr rig");          // the tracking space origin in the world
// ... build the scene ...

if (!XrSession.TryCreate(scene, new XrSessionOptions { ReferenceSpace = XrReferenceSpace.Stage },
                         out XrSession? xr, out string why))
{
    Console.WriteLine(why);                           // no runtime / headset: fall back to the desktop view
    return;
}

using (xr)
{
    while (!xr!.ShouldExit)
    {
        xr.PollEvents();                              // begins / ends the session as the runtime asks
        if (xr.IsRunning)
        {
            xr.TryRenderFrame(rig);                   // blocks in xrWaitFrame: paced by the headset
        }
        else
        {
            Thread.Sleep(50);
        }
    }
}
```

- **Graphics binding.** `XrGraphicsApi.Auto` uses D3D12 (`XR_KHR_D3D12_enable`) on Windows when the
  runtime offers it, otherwise Vulkan (`XR_KHR_vulkan_enable2`, Windows and Linux). For D3D12 the renderer's
  device is opened on the adapter whose LUID the runtime asks for; for Vulkan the runtime creates the
  instance and device (`xrCreateVulkanInstanceKHR` / `xrCreateVulkanDeviceKHR`) and wgpu adopts them through
  wgpu-hal (`Instance::from_raw`, `expose_adapter`, `device_from_raw`).
- **Swapchains.** One colour swapchain per eye at the recommended size (`ResolutionScale` scales it, the
  runtime's maximum clamps it). The format is the first 8 bit sRGB format in the runtime's preference
  order (RGBA or BGRA). Every swapchain image is wrapped once as a wgpu texture
  (`create_texture_from_hal`), so the renderer's post chain writes straight into the image the compositor
  reads - no copies.
- **Frame.** `xrWaitFrame` → `xrBeginFrame` → `xrLocateViews` for the predicted display time → for each eye:
  acquire, wait, render the eye's pose and asymmetric field of view (`Camera.OffAxis`, the same maths as
  `StereoRig`), release → `xrEndFrame` with one projection layer. A frame the runtime says not to render,
  or one without valid tracking, is ended with no layers and `TryRenderFrame` returns `false`.
- **Camera rig.** Poses come in the reference space (`Local` seated, `Stage` floor level - falling back to
  `Local` when there is no stage). The rig node places that space in the world: move or turn the rig to
  move the viewer. Two child nodes ("xr left eye", "xr right eye") are created under it on first use.
- **Blend mode.** Opaque where offered; HoloLens only offers additive (black is see-through), reported as
  `Info.BlendMode`.
- **Lifecycle.** READY → begin, STOPPING → end, EXITING / LOSS_PENDING → `ShouldExit`; dispose the session
  then. `RequestExit()` asks the runtime to wind it down. Call everything from one thread, off the UI
  thread.
- **No runtime.** `XrSession.Create` throws a `ThreeNetException` whose `Status` is
  `XrSession.UnavailableStatus` (-6) when there is no loader, runtime, headset or usable graphics binding;
  `TryCreate` returns `false` with the reason. Builds without the `xr` feature, and platforms other than
  Windows and Linux (Android, macOS, iOS, the browser), report the same.

Limits, stated plainly:

- **Verified:** the build (with and without `xr`), the no-runtime path (.NET and Rust tests) and the
  pure parts - field of view to projection, pose to view matrix, swapchain format, blend mode, graphics API
  and Vulkan version choice, swapchain size, lifecycle rules - by unit tests. **Not verified here:** the
  session against a real runtime and headset; the development machine has no OpenXR runtime. Treat the
  first run on a headset as the real test.
- Each eye is a full render (two passes, shadow maps included); there is no multiview yet.
- Depth is not submitted (`XR_KHR_composition_layer_depth`), so runtimes cannot use it for reprojection.
- Motion blur is forced off (the two eyes would blur into each other); other renderer settings apply.
- Controllers and hand input are not bound yet; read input from `Gamepads` or your own OpenXR actions.
- Android standalone headsets (Quest) need the Android loader initialisation and are not covered.

---

Three.Net - Gravicode Studios, led by Kang Fadhil.
