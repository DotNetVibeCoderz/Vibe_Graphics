# Blitz.Net.AI — Game AI, Navigation and Generative AI

`Blitz.Net.AI` is one package with four namespaces:

| Namespace | What it gives you |
|---|---|
| `Blitz.Net.AI.Behavior` | Behavior trees, finite state machines, utility AI, steering behaviours, flocking and a spatial hash |
| `Blitz.Net.AI.Navigation` | Managed A* (implements core `IGridPathfinder`), flow fields, path smoothing, a navmesh with a funnel path |
| `Blitz.Net.AI.Procedural` | Noise, caves, BSP dungeons, drunkard walk, Wave Function Collapse, Poisson disk (see [procedural.md](procedural.md)) |
| `Blitz.Net.AI.Llm` | LLM clients (OpenAI, Azure OpenAI, DeepSeek, Anthropic), NPC dialogue, AI level generator, code assistant, asset prompts |

The package is Native AOT and trimming safe (no reflection, source-generated JSON) and works on WebAssembly.

```xml
<PackageReference Include="Blitz.Net.AI" Version="0.1.0" />
```

---

## 1. Behavior

### Quick start: a guard behavior tree

```csharp
using Blitz.Net.AI.Behavior;

static readonly BlackboardKey<bool> SeesPlayer = BlackboardKey<bool>.Create("seesPlayer");

var tree = new BehaviorTreeBuilder()
    .ReactiveSelector("root")
        .Sequence("attack")
            .Condition("sees player", c => c.Blackboard.Get(SeesPlayer))
            .Cooldown(1.5f).Do("swing", c => { c.AgentAs<Guard>().Swing(); return NodeStatus.Success; })
        .End()
        .Sequence("patrol")
            .Do("walk to waypoint", c => c.AgentAs<Guard>().MoveToWaypoint())   // returns Running until it arrives
            .Wait(2f)
        .End()
    .End()
    .Build();

// One tree, many guards: each instance keeps its own state.
var brain = tree.CreateInstance(agent: guard);
brain.Blackboard.Set(SeesPlayer, false);

// every frame
brain.Tick(time.Delta);
```

### Key concepts

- **Status**: every node returns `Success`, `Failure` or `Running`. A `Running` node is resumed on the next tick.
- **Shared definition, per-agent state**: a `BehaviorTree` is immutable. `CreateInstance()` gives each agent a flat `NodeState[]`, so ticking allocates nothing and thousands of agents can share one tree.
- **Composites**: `Sequence` (AND, remembers the running child), `Selector` (OR, remembers the running child), `ReactiveSelector` (re-checks higher priorities each tick and halts lower running branches), `Parallel(successPolicy, failurePolicy)` with `RequireOne`/`RequireAll`, and `RandomSelector` (seeded shuffle per run).
- **Decorators** wrap the next node and close automatically: `Inverter`, `Succeeder`, `Repeat(count)`, `Retry(n)`, `Cooldown(seconds)`, `TimeLimit(seconds)`, `If(condition)`.
- **Leaves**: `Do(action)`, `Condition(predicate)`, `Wait(seconds)`, `Succeed()`, `Fail()`, or any custom `BtNode` via `Node(...)`.
- **Halting**: when a branch is interrupted (time limit, reactive selector, failed condition), running nodes get `OnHalt`. Pass an `onHalt` callback to `Do(...)` to stop animations or release reservations.
- **Blackboard**: typed keys (`BlackboardKey<T>`) store values in typed slots, so there is no boxing. Blackboards can chain to a `Parent` (for squad memory).
- **Debugging**: `instance.GetSnapshot(list)` returns name, depth, last status and whether the node ran this frame, ready for an editor overlay. `ToDebugString()` gives an indented text view.

### State machines

```csharp
enum Mode { Idle, Chase, Attack }
var fsm = new StateMachine<Mode>(Mode.Idle);
fsm.Configure(Mode.Idle).Transition(Mode.Chase, () => seesPlayer);
fsm.Configure(Mode.Chase)
   .OnEnter(() => speed = 120)
   .OnUpdate(dt => MoveTowardsPlayer(dt))
   .Transition(Mode.Attack, () => inRange)
   .Transition(Mode.Idle, () => !seesPlayer, minTime: 0.5f);   // debounce
fsm.AnyTransition(Mode.Idle, () => stunned);
fsm.StateChanged += (from, to) => Log($"{from} -> {to}");
fsm.Update(dt);
fsm.RevertToPrevious();   // e.g. resume after an interruption
```

### Utility AI

```csharp
var ai = new UtilityReasoner<Villager>();
ai.Add("eat", v => v.Eat())
  .Consider("hunger", v => v.Hunger, ResponseCurve.Quadratic)
  .Consider("has food", v => v.Food > 0 ? 1 : 0, ResponseCurve.Threshold(0.5f));
ai.Add("sleep", v => v.Sleep()).Consider("fatigue", v => v.Fatigue, ResponseCurve.Logistic(12, 0.6f));
ai.Think(villager);   // scores, picks (with inertia), executes
```

Considerations return 0..1 inputs shaped by a `ResponseCurve` (linear, polynomial, logistic, step, sine). Scores are multiplied with the compensation factor from *Behavioral Mathematics for Game AI*; a zero vetoes the action. `UtilitySelection.WeightedRandomTop` picks randomly among the top N (seeded, so deterministic).

### Steering and flocking

```csharp
var agent = new SteeringAgent(position, maxSpeed: 120, maxForce: 400);
var force = Steering.Arrive(agent.Position, agent.Velocity, target, agent.MaxSpeed, slowingRadius: 80)
          + Steering.ObstacleAvoidance(agent.Position, agent.Velocity, obstacles, lookAhead: 60, agentRadius: 8, maxForce: 400);
agent.Integrate(force, dt);

// thousands of boids
var flock = new FlockSimulation(10_000, new FlockSettings { Bounds = new Rect(0, 0, 1920, 1080) });
flock.Settings.Target = mouseWorld;
flock.Step(dt);
foreach (var p in flock.Positions) batch.FillCircle(p, 1.5f, Color.Cyan);
```

All behaviours are pure functions returning a force: `Seek`, `Flee`, `Arrive`, `Wander`, `Pursue`, `Evade`, `ObstacleAvoidance` (circles), `Separation`, `Alignment`, `Cohesion`. `SpatialHash` answers radius queries in O(neighbours) and is rebuilt per frame with a counting sort.

---

## 2. Navigation

```csharp
using Blitz.Net.Navigation;      // core NavGrid, GridPoint, IGridPathfinder
using Blitz.Net.AI.Navigation;

var grid = new NavGrid(64, 48) { CellSize = 16 };
grid.FillRect(10, 0, 2, 40, 0);         // a wall
grid.SetCost(30, 20, 4);                // mud

IGridPathfinder finder = new AStarPathfinder();
var path = new List<GridPoint>();
if (finder.FindPath(grid, new(1, 1), new(60, 40), path))
{
    var waypoints = new List<GridPoint>();
    PathSmoother.Smooth(grid, path, waypoints, maxCost: 1);   // string pulling across cheap terrain only
}

// Many units, one goal: a flow field
var field = new FlowField(grid);
field.Compute(new GridPoint(60, 40));
Vector2 dir = field.SampleWorld(unit.Position);
if (field.IsStale) field.Compute(goal);   // the grid changed

// Any-angle paths over a navmesh built from the grid
var mesh = NavMesh.FromGrid(grid);
var corners = new List<Vector2>();
mesh.FindPath(startWorld, goalWorld, corners);
```

**Cost rules** (shared with the Rust pathfinder, which must return identical optimal costs): cost byte 0 blocks; a straight step costs the destination cell's cost; a diagonal step costs √2 × the destination cost and is only allowed when both orthogonal neighbours are walkable (no corner cutting). `GridMoves.PathCost(grid, path)` computes a path's cost under these rules.

| Type | Purpose |
|---|---|
| `AStarPathfinder` | `IGridPathfinder`; binary heap, generation-stamped buffers, `Heuristic` = `Auto` (octile/Manhattan scaled by the cheapest cell), `Euclidean` or `None` (Dijkstra). `LastPathCost`, `LastExpandedCount`. |
| `FlowField` | Dijkstra integration field (`Integration`, `CostAt`) + direction field (`GetDirection`, `NextCell`, `SampleWorld`); supports several goals. |
| `PathSmoother` | `HasLineOfSight` (supercover, no corner squeezing) and `Smooth` (greedy string pulling). |
| `NavMesh` | Convex polygons + portals, `FromGrid` (merges equal-cost cells into rectangles), `AddPolygon`/`AutoLink`/`Link`, A* over polygons + simple stupid funnel algorithm. |
| `GridMoves` | The move rules and `PathCost`. |

---

## 3. Generative AI (`Blitz.Net.AI.Llm`)

### Provider setup

Every feature takes an `ILlmClient?`. When it is `null`, features use their offline path (scripted dialogue, procedural levels, code templates), so a game never depends on a network.

The easiest setup is environment variables plus `LlmClientFactory.FromEnvironment()`:

| Variable | Meaning |
|---|---|
| `BLITZ_LLM_PROVIDER` | `openai`, `azure`, `deepseek`, `anthropic`, `compatible` (any OpenAI-format server such as Ollama or vLLM) or `none` |
| `BLITZ_LLM_ENDPOINT` | Base URL. Required for `azure` (e.g. `https://my-resource.openai.azure.com`) and `compatible` (e.g. `http://localhost:11434/v1`) |
| `BLITZ_LLM_API_KEY` | API key |
| `BLITZ_LLM_MODEL` | Model id or Azure deployment name (e.g. `gpt-5-mini`, `deepseek-chat`, `claude-opus-5-5`) |
| `BLITZ_LLM_WORKSPACE_ID` | Anthropic only, for API keys that are not scoped to a workspace |

```csharp
ILlmClient? llm = LlmClientFactory.FromEnvironment();

// or explicitly
var azure  = OpenAICompatibleClient.ForAzure("https://my-res.openai.azure.com", key, "gpt-5-mini"); // {endpoint}/openai/v1/chat/completions + api-key header
var openai = OpenAICompatibleClient.ForOpenAI(key, "gpt-5-mini");
var deep   = OpenAICompatibleClient.ForDeepSeek(key, "deepseek-chat");                              // https://api.deepseek.com
var claude = new AnthropicClient(new AnthropicClientOptions { ApiKey = key, Model = "claude-opus-5-5", Effort = "low" });

string text = await llm!.AskAsync("You are a pirate.", "Greet the player in one line.");
await foreach (var chunk in llm.StreamAsync(LlmRequest.From("You are a bard.", "Sing a short verse.")))
    Console.Write(chunk);
```

Provider notes:

- **OpenAI-format clients** pick `max_completion_tokens` for gpt-5 / o-series models and `max_tokens` otherwise. If the server rejects either parameter, or rejects a custom `temperature` (gpt-5-class models only accept the default), the client retries once without it and remembers. Choose the header with `AuthStyle` (`Bearer` or `ApiKeyHeader`). Reasoning models spend part of the token budget on hidden reasoning, so keep `MaxTokens` generous (the default is 4096). `ReasoningEffort` sets `reasoning_effort`.
- **AnthropicClient** calls the Messages API (`/v1/messages`, `anthropic-version: 2026-10-21`) with raw HTTP and source-generated JSON, and needs no SDK. The default model is `claude-opus-5-5`. On this API version `temperature` is not accepted, so the client does not send it. `Effort` (`low` to `max`) controls thinking depth and latency; `low` suits NPC chatter. For Opus 5.5, Opus 5, Sonnet 5.5 and Fable 5.1/5.2 it enables server-side refusal fallbacks (`fallbacks: "default"`) by default; turn this off with `ServerSideFallback = false`. Only `text` blocks are returned (thinking blocks are skipped), and `LlmResponse.IsRefusal` reports `stop_reason: "refusal"`.
- Errors throw `LlmException` with the HTTP status and the provider's message. Keys never appear in messages.

### NPC dialogue

```csharp
var dialogue = new DialogueSystem(LlmClientFactory.FromEnvironment());
dialogue.World.Set("time_of_day", "night");
dialogue.World.Set("player_gold", 12);

var mara = dialogue.Add(new NpcPersona
{
    Name = "Mara", Role = "innkeeper of the Rusty Mug", Personality = "warm but nosy",
    SpeakingStyle = "short sentences, calls everyone 'dear'",
    Facts = { "The mill burned down last week.", "A stranger in a red cloak rented the attic." },
    Actions = { "open_shop", "give_quest" },
});
mara.State.Set("mood", "tired");

NpcReply reply = await dialogue.TalkAsync("Mara", "Any news?");
ShowBubble(reply.Text);
PlayEmote(reply.Emotion);                 // one of persona.Emotions
if (reply.Action == "open_shop") OpenShop();
```

- The system prompt contains the persona, the known facts (the model is told not to invent others), world and NPC state, and a summary of earlier conversation.
- The model answers in JSON (`say`, `emotion`, `action`, `tags`). `NpcAgent.ParseReply` also accepts prose with inline `[emotion: happy]` tags. Unknown emotions become `neutral` and actions that are not allowed are dropped.
- `ConversationMemory` keeps the last turns verbatim. When the history is over `TokenBudget`, it folds older turns into a summary, using the LLM when available and an extractive summary otherwise.
- **Offline fallback**: each NPC has a `DialogueTree` (keyword-matched options). A default tree is built from the persona's facts, or you can provide your own. Provider errors, refusals and empty answers also fall back (`reply.FromFallback`, `reply.Error`).

### AI level generator

```csharp
var gen = new AiLevelGenerator(llm);   // llm may be null -> procedural
GeneratedLevel level = await gen.GenerateAsync(new LevelRequest { Width = 40, Height = 24, Theme = "flooded crypt", Difficulty = 3, Seed = 7 });
// level.Source: Llm, LlmRepaired or Procedural; level.Issues explains why
NavGrid nav = level.Grid.ToNavGrid(16);
```

The model must return strict JSON: `{"legend": {...}, "rows": ["#####", ...]}`, using the characters `# . S E D ~ T M` (wall, floor, spawn, exit, door, water, treasure, monster). Each result is validated for size, allowed characters, a closed border, exactly one `S` and one `E`, and every walkable cell reachable from `S`. Invalid output is repaired (rows padded or cropped, unknown characters turned into walls, regions connected with corridors, spawn and exit placed) or retried with feedback. If that still fails, the generator falls back to a deterministic procedural level chosen by theme (caves, organic or dungeon).

### Code assistant

```csharp
var assistant = new AiCodeAssistant(llm);
CodeAssistantResult r = await assistant.GenerateAsync("a top-down ship that shoots asteroids with the mouse");
File.WriteAllText("ShipGame.cs", r.Code);
```

The prompt includes an embedded cheat-sheet of the engine's real public API (`AiCodeAssistant.CheatSheet`), so generated code uses existing types. Offline, it returns a runnable `Game` template. The CLI will expose this as `blitz ai "..."`.

### Asset prompts

```csharp
var prompts = new AiAssetPrompts(AssetStyle.PixelArt16);
AssetPrompt sheet = prompts.SpriteSheet("knight", ["idle", "walk", "attack"], framesPerRow: 6, frameSize: 64);
AssetPrompt tile  = prompts.Tile("mossy cobblestone", 32);
var layers        = prompts.ParallaxLayers("misty pine forest at dusk");
// send sheet.Prompt / sheet.NegativePrompt to any image model; Width/Height/TransparentBackground are filled in
```

This class only builds text prompts and never calls an image API. Reusing one `AssetStyle` keeps a whole asset set consistent.

---

## API overview

| Type | Namespace | Purpose |
|---|---|---|
| `BehaviorTreeBuilder`, `BehaviorTree`, `BehaviorTreeInstance` | Behavior | Build, share and tick behavior trees |
| `BtNode`, `CompositeNode`, `DecoratorNode`, `NodeState` | Behavior | Custom nodes |
| `Blackboard`, `BlackboardKey<T>` | Behavior | Typed, boxing-free agent memory |
| `StateMachine<TState>` | Behavior | Enum FSM with transitions and history |
| `UtilityReasoner<T>`, `UtilityAction<T>`, `ResponseCurve` | Behavior | Utility AI |
| `Steering`, `SteeringAgent`, `FlockSimulation`, `SpatialHash` | Behavior | Movement, crowds and neighbour queries |
| `AStarPathfinder`, `FlowField`, `PathSmoother`, `NavMesh`, `GridMoves` | Navigation | Pathfinding |
| `ILlmClient`, `LlmRequest`, `LlmResponse`, `ChatMessage` | Llm | Provider-neutral chat |
| `OpenAICompatibleClient`, `AnthropicClient`, `LlmClientFactory` | Llm | Providers |
| `NpcAgent`, `NpcPersona`, `DialogueSystem`, `DialogueTree`, `ConversationMemory`, `GameStateContext` | Llm | NPC dialogue |
| `AiLevelGenerator`, `LevelRequest`, `GeneratedLevel` | Llm | LLM levels with validation and fallback |
| `AiCodeAssistant`, `AiAssetPrompts`, `AssetStyle` | Llm | Code and art prompts |

## Performance notes

- `BehaviorTreeInstance.Tick` and `AStarPathfinder.FindPath` allocate nothing after warm-up, and the tests check this. A* uses generation stamps instead of clearing arrays, and a lazy-deletion binary heap.
- On a desktop CPU, `FlockSimulation` steps 2,000 boids in about 0.8 ms and 10,000 in about 4 ms. Velocities are double-buffered and the update runs through `JobScheduler`, so parallel and serial runs give identical results. On WebAssembly it runs single-threaded.
- On a 256×256 grid with 25% obstacles, a corner-to-corner A* takes about 10 ms and a full flow field about 19 ms. Recompute flow fields only when `IsStale` is true or the goal moves.
- `SpatialHash` works best when the cell size is close to the query radius.
- LLM calls are async and never block the game loop. Start them from `Update` and apply the result when the task completes.

## Limitations

- `ParallelNode` supports up to 64 children and `RandomSelectorNode` up to 256. A node instance can appear only once in a tree.
- The A* heuristic is scaled by the cheapest cell cost, which is cached per `NavGrid.Version`. If you write `NavGrid.Costs` directly, call a `SetCost` (or create a new pathfinder) so the cache refreshes.
- `NavMesh.FromGrid` builds rectangles (4-connected); its A* runs over polygons, so a path is shortest within its corridor but is not guaranteed globally optimal. General polygon meshes must be convex and linked through shared edges.
- Path smoothing checks walkability only (use `maxCost` on weighted grids).
- LLM clients cover chat completion and streaming text. They do not support tool calling or images. The token estimate used for memory trimming is a heuristic (about 4 characters per token).
- LLM output is non-deterministic. Use the offline path or the procedural fallback when you need reproducible results.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
