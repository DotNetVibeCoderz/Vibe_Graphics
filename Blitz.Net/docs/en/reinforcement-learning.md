# Reinforcement learning (Blitz.Net.RL)

`Blitz.Net.RL` connects Blitz.Net games to **RLNet** (`Gravicode.RLNet` 0.3.0), a dependency-free reinforcement
learning library for .NET with PPO, A2C and DQN.

- You describe your game as an `IBlitzEnvironment`.
- You train it headless at a fixed step, either as one blocking call or a little every frame while the game keeps
  rendering.
- You run the trained policy in a scene with `RlAgentNode`.
- You can use the same policies as **playtesting bots**, which report whether a level can be finished, how much of
  it gets explored and where the bots get stuck.

![RL agents demo](../images/demo-rl.png)

## Quick start

```csharp
using Blitz.Net.RL;

// 1. Describe the game.
public sealed class Chase : IBlitzEnvironment
{
    public string Name => "Chase";
    public int ObservationSize => 4;
    public int ActionCount => 4;
    public bool IsTerminal => _caught;
    public void Reset(int seed) { /* place things using only `seed` */ }
    public void BuildObservation(Span<float> o) { /* relative positions, scaled to [-1, 1] */ }
    public void ApplyAction(int action) => _move = action;
    public void Advance(float dt) { /* one fixed simulation step */ }
    public float CollectReward() { var r = _reward; _reward = 0; return r; }
    // ...
}

// 2. Train (headless, 8 copies stepped together).
var spec = new PolicySpec(observationSize: 4, actionCount: 4) { HiddenSizes = [32, 32] };
var result = RlTrainer.Train(() => new Chase(), spec, new RlTrainingOptions
{
    Copies = 8, MaxSteps = 100_000, SolveThreshold = 0.9f,
    Environment = new BlitzEnvironmentOptions { StepsPerDecision = 4, MaxEpisodeSteps = 300 },
});
result.Policy.Save("chase.rlnet");                 // RLNet checkpoint format

// 3. Run it in the game.
var brain = RlPolicy.Load("chase.rlnet", spec);
npc.AddChild(new RlAgentNode
{
    Policy = brain, DecisionInterval = 4 / 60f,
    ObservationBuilder = o => npcLogic.Observe(o),
    ActionHandler = a => npcLogic.Act(a),
});
```

Live training while the game renders, as the gallery demo does:

```csharp
var session = new RlTrainingSession(() => new Chase(), spec, new RlTrainingOptions { Copies = 8 });
// every frame:
session.StepFor(TimeSpan.FromMilliseconds(8));     // or session.Step(64) for a fixed slice
float avg = session.AverageReturn;                  // EpisodeReturns has the whole curve
```

Playtesting a level:

```csharp
var report = PlaytestBot.Run(() => new MyLevel(), brain, new PlaytestOptions { Episodes = 50, Bounds = new Rect(0, 0, 40, 20) });
Console.WriteLine(report);   // "47/50 completed (94%), coverage 81%, 2 stuck point(s) ..."
report.RenderHeatmap(8).SavePng("coverage.png");
```

## Key concepts

- **`IBlitzEnvironment`** has five jobs:
  - `Reset(seed)`
  - `BuildObservation(span)`
  - `ApplyAction(int)`
  - `Advance(dt)`, one fixed step
  - `CollectReward()` and `IsTerminal`

  Use only the seed for randomness, so episodes replay exactly.
- **`SceneTreeEnvironment`** is a base class for environments built from a `SceneTree`. The tree is rebuilt on reset
  and stepped with `FixedUpdate` and `Update`, and it is never drawn.
- **`BlitzRlEnvironment`** adapts an `IBlitzEnvironment` to RLNet's `IDiscreteEnvironment`.
  - It applies `StepsPerDecision` (frame skip) and adds up the reward over those steps.
  - RLNet's terminated/truncated split is respected. The time limit truncates and never terminates, so value
    targets stay correct.
- **Vectorised training.** `RlTrainingSession` wraps an RLNet `DiscreteVectorEnvironment`, so one network pass picks
  every copy's action.
  - `Parallel` steps copies on worker threads. Use it only when one step is expensive, such as physics.
  - Parallel stepping is turned off automatically when `JobScheduler.Enabled` is false, as it is in the browser.
- **`PolicySpec`** records what an RLNet checkpoint does not: the algorithm (Ppo, A2C or Dqn), the layer sizes and
  the hyper-parameters.
  - `RlPolicy.Load(path, spec)` rebuilds the network and restores the checkpoint.
  - A mismatched shape throws `InvalidDataException` before anything changes.
  - Checkpoints are RLNet's own `.rlnet` files, so the RLNet console can open them too.
- **Deterministic inference.** `RlPolicy.Act(obs)` returns the policy's most likely action. It makes no random
  draws and does not allocate, so a given observation always gives the same action: replays and NPCs are
  reproducible, and so are playtests.
  - `RlAgentNode.Deterministic = false` samples instead, which varies NPCs that share one policy.
  - Training with the same seed is reproducible as well; a test checks this.
- **NPC policies.** Train once, ship the `.rlnet` file, and have every NPC's `RlAgentNode` reference one shared
  `RlPolicy`.
  - Scenes save the node's `PolicyPath` and its spec, and reload the checkpoint through the scene's
    `AssetManager`.
  - `RlAgentNode` is registered with `NodeRegistry` automatically, through a module initializer with no
    reflection.
- **Playtesting bots.** The environment implements `IPlaytestProbe`: `AgentPosition`, `LevelCompleted` and,
  optionally, `IsWalkable`. `PlaytestBot.Run` reports:
  - the completion rate and the average number of decisions to finish
  - a coverage grid and heatmap
  - stuck points, where the agent stayed within `StuckRadius` for `StuckDecisions` decisions

  `TrainAndPlaytest` trains and then playtests in one call.

## API overview

| Type | Purpose |
|---|---|
| `IBlitzEnvironment`, `BlitzEnvironmentOptions` | The game contract and its stepping (fixed step, frame skip, episode limit) |
| `BlitzRlEnvironment` | Adapter to RLNet `IDiscreteEnvironment` |
| `SceneTreeEnvironment` | Base class for headless scene-based environments |
| `PolicySpec`, `RlPolicy` | Network shape, `Act`, `Save`/`Load`, `ToBytes`/`FromBytes` |
| `RlTrainingSession` | Incremental vectorised training: `Step`, `StepFor`, `EpisodeReturns`, `AverageReturn`, `EpisodeCompleted` |
| `RlTrainer` | `Train` (blocking), `Run(session)`, `Evaluate` (deterministic mean return) |
| `RlAgentNode` | Runs a policy in a scene on an interval; serializable |
| `PlaytestBot`, `PlaytestOptions`, `PlaytestReport`, `IPlaytestProbe`, `StuckPoint` | Playtesting |

## Performance notes

- The gallery's coin arena trains at about **40,000 transitions per second** on one desktop core, with PPO, a
  [24, 24] network and 8 copies. It reaches a good policy, average return about 18, in about 3 seconds.
- The step loop does not allocate. Observations are copied into reused buffers, and RLNet's forward and backward
  passes are allocation-free. Only completed episodes add an entry to `EpisodeReturns`.
- For live training, `StepFor(budget)` keeps the frame rate steady. Larger rollouts (PPO's `RolloutLength`) mean
  fewer but longer updates, and those can cause a frame hitch. Size the rollout and budget together.
- RLNet is fully managed and uses `Vector<T>` SIMD, so it runs in the browser (WASM) without native code. It is
  slower there, so keep live budgets small.

## Limitations

- Only discrete actions are supported (PPO, A2C, DQN). RLNet's continuous agents (SAC, TD3, continuous PPO) are not
  wrapped yet.
- `PolicySpec` has to be kept alongside the checkpoint. RLNet checkpoints store weights, not architecture.
- Pixel observations are not supported. Feature vectors work far better at this network size.
- Playtesting covers whatever the policy does. It can only show that a level *can* be finished, not that it is fun.
  Stuck detection is a heuristic based on radius and duration.
- The RL demo's pretrained policy is stored as base64 in `AiContentRegistration.cs`, because the samples project only
  embeds demo sources. A real game would ship the `.rlnet` file as an asset.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
