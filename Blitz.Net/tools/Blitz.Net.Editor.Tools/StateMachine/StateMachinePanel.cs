using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Graph;
using Blitz.Net.Editor.Tools.Tilemap;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.Tools.StateMachine;

/// <summary>Editable copy of an <see cref="AnimationStateMachine"/> plus graph layout, converted to and from the core JSON.</summary>
public sealed class StateMachineModel
{
    /// <summary>Node meta key that stores the graph layout ("Idle=40,60;Run=260,60;*any=40,220").</summary>
    public const string LayoutMeta = "editor.graph";
    /// <summary>Id of the pseudo "Any state" node.</summary>
    public const string AnyId = "*any";

    public sealed class State
    {
        public string Name = "State";
        public string? Clip;
        public string? BlendParam;
        public List<(float Threshold, string Clip)> Blend = [];
        public string? SpeedParam;
        public float Speed = 1f;
    }

    public sealed class Transition
    {
        public string? From;
        public string To = "";
        public float? Exit;
        public bool Sync;
        public List<TransitionCondition> Conditions = [];
    }

    public List<State> States { get; } = [];
    public List<Transition> Transitions { get; } = [];
    public List<(string Name, float Value)> Parameters { get; } = [];
    public Dictionary<string, Point> Layout { get; } = new(StringComparer.Ordinal);

    public static StateMachineModel From(AnimatedSprite2D sprite)
    {
        var m = new StateMachineModel();
        if (sprite.StateMachine is { } sm)
        {
            foreach (var s in sm.States)
                m.States.Add(new State
                {
                    Name = s.Name, Clip = s.Clip, BlendParam = s.BlendTree?.Parameter, Blend = s.BlendTree?.Entries.ToList() ?? [],
                    SpeedParam = s.SpeedParameter, Speed = s.SpeedMultiplier,
                });
            foreach (var t in sm.Transitions)
                m.Transitions.Add(new Transition { From = t.From, To = t.To, Exit = t.ExitTime, Sync = t.SyncTime, Conditions = t.Conditions.ToList() });
            foreach (var (k, v) in sm.Parameters) m.Parameters.Add((k, v));
        }
        if (sprite.Meta.TryGetValue(LayoutMeta, out var layout))
            foreach (var part in layout.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.LastIndexOf('='), comma = part.LastIndexOf(',');
                if (eq > 0 && comma > eq && double.TryParse(part[(eq + 1)..comma], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    && double.TryParse(part[(comma + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                    m.Layout[part[..eq]] = new Point(x, y);
            }
        return m;
    }

    /// <summary>Builds the runtime machine (states first, so transitions can refer to them).</summary>
    public AnimationStateMachine? Build()
    {
        if (States.Count == 0) return null;
        var sm = new AnimationStateMachine();
        foreach (var s in States)
        {
            BlendTree1D? bt = null;
            if (s.BlendParam != null && s.Blend.Count > 0) { bt = new BlendTree1D(s.BlendParam); foreach (var (t, c) in s.Blend) bt.Add(t, c); }
            sm.AddState(new AnimationState { Name = s.Name, Clip = bt == null ? s.Clip ?? s.Name : s.Clip, BlendTree = bt, SpeedParameter = s.SpeedParam, SpeedMultiplier = s.Speed });
        }
        foreach (var t in Transitions)
        {
            if (States.All(s => s.Name != t.To) || (t.From != null && States.All(s => s.Name != t.From))) continue;
            var tr = sm.AddTransition(t.From, t.To, t.Exit, t.Sync);
            tr.Conditions.AddRange(t.Conditions);
        }
        foreach (var (n, v) in Parameters) sm.SetFloat(n, v);
        return sm;
    }

    /// <summary>The <c>"stateMachine"</c> JSON value ("null" when there are no states).</summary>
    public string ToJson()
    {
        var sm = Build();
        if (sm == null) return "null";
        using var ms = new MemoryStream();
        using (var w = new System.Text.Json.Utf8JsonWriter(ms)) sm.Write(w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public string LayoutString() =>
        string.Join(';', Layout.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => string.Create(CultureInfo.InvariantCulture, $"{kv.Key}={kv.Value.X:0},{kv.Value.Y:0}")));

    /// <summary>Lays states out on a grid (entry first), with "Any state" underneath.</summary>
    public void AutoLayout()
    {
        Layout.Clear();
        int cols = Math.Max(2, (int)Math.Ceiling(Math.Sqrt(States.Count)));
        for (int i = 0; i < States.Count; i++) Layout[States[i].Name] = new Point(60 + (i % cols) * 240, 40 + (i / cols) * 130);
        Layout[AnyId] = new Point(60, 40 + ((States.Count + cols - 1) / cols) * 130);
    }

    public void RenameState(string from, string to)
    {
        foreach (var s in States) if (s.Name == from) s.Name = to;
        foreach (var t in Transitions) { if (t.From == from) t.From = to; if (t.To == from) t.To = to; }
        if (Layout.Remove(from, out var p)) Layout[to] = p;
    }

    public void RemoveState(string name)
    {
        States.RemoveAll(s => s.Name == name);
        Transitions.RemoveAll(t => t.From == name || t.To == name);
        Layout.Remove(name);
    }

    public string UniqueStateName(string stem)
    {
        if (States.All(s => s.Name != stem)) return stem;
        for (int i = 2; ; i++) if (States.All(s => s.Name != stem + i)) return stem + i;
    }

    public static string ConditionText(TransitionCondition c) => c.Op switch
    {
        CompareOp.Greater => $"{c.Parameter} > {Style.F(c.Value)}",
        CompareOp.Less => $"{c.Parameter} < {Style.F(c.Value)}",
        CompareOp.Equal => $"{c.Parameter} == {Style.F(c.Value)}",
        CompareOp.NotEqual => $"{c.Parameter} != {Style.F(c.Value)}",
        CompareOp.IsTrue => c.Parameter,
        CompareOp.IsFalse => "!" + c.Parameter,
        _ => "trigger " + c.Parameter,
    };

    /// <summary>Records the change from <paramref name="before"/> to this model on <paramref name="sprite"/> as one undo step.</summary>
    public bool Commit(SceneDocument doc, AnimatedSprite2D sprite, StateMachineModel before, string name)
    {
        string oldJson = before.ToJson(), newJson = ToJson();
        string oldLayout = before.LayoutString(), newLayout = LayoutString();
        var cmds = new List<IEditorCommand>();
        if (oldJson != newJson) cmds.Add(new SetPropertyCommand(doc, sprite, "stateMachine", oldJson, newJson));
        if (oldLayout != newLayout) cmds.Add(new MetaCommand(doc, sprite, LayoutMeta, newLayout.Length == 0 ? null : newLayout));
        if (cmds.Count == 0) return false;
        doc.Undo.Execute(new CompositeCommand(name, cmds));
        return true;
    }
}

/// <summary>The dockable State Machine graph ("animation.statemachine").</summary>
public sealed class StateMachinePanel : IEditorPanel
{
    public const string PanelId = "animation.statemachine";
    public string Id => PanelId;
    public string Title => "State Machine";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new StateMachineView(context);
}

/// <summary>Graph of the selected <see cref="AnimatedSprite2D"/>'s state machine with a side form; highlights the live state in play mode.</summary>
internal sealed class StateMachineView : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly GraphCanvas _canvas = new() { ShowMinimap = true, EmptyText = "No states yet. Press + State, or Create from animations." };
    private readonly StackPanel _form = new();
    private readonly TextBlock _title = Style.T("", 12.5, Style.Text, FontWeight.SemiBold);
    private readonly Border _live = Style.Chip("EDIT", Style.Muted);
    private readonly DispatcherTimer _liveTimer;
    private AnimatedSprite2D? _sprite;
    private StateMachineModel _model = new();
    private bool _queued, _fitPending = true;
    private string? _lastLive;
    private string? _lastPrev;

    public StateMachineView(EditorContext ctx)
    {
        _ctx = ctx;
        Background = Style.B(Style.Panel);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        bar.Children.Add(Style.Chip("STATE MACHINE", Style.Violet));
        bar.Children.Add(_title);
        bar.Children.Add(Style.Separator());
        bar.Children.Add(Style.LabelButton(Icons.Plus, "State", () => AddState(null), "Add a state"));
        bar.Children.Add(Style.LabelButton(Icons.Film, "From animations", CreateFromAnimations, "Add a state for every animation that has none"));
        bar.Children.Add(Style.LabelButton(Icons.Layout, "Auto layout", () => Edit("Auto layout", m => m.AutoLayout(), refit: true)));
        bar.Children.Add(Style.IconButton(Icons.Frame, "Fit (F)", () => _canvas.FitToContent()));
        bar.Children.Add(Style.IconButton(Icons.Trash, "Delete selection (Delete)", DeleteSelection));
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(Style.T("drag ⊕ on a state to add a transition", 11, Style.Dim));
        right.Children.Add(_live);
        var dock = new DockPanel { LastChildFill = false };
        dock.Children.Add(bar);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        var top = Style.Toolbar(dock);
        SetDock(top, Dock.Top);
        Children.Add(top);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1,300") };
        body.Children.Add(_canvas);
        var rule = new Border { Background = Style.B(Style.Line) };
        Grid.SetColumn(rule, 1);
        body.Children.Add(rule);
        var side = new ScrollViewer { Content = _form, Background = Style.B(Style.Panel), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(side, 2);
        body.Children.Add(side);
        Children.Add(body);

        _canvas.SelectionChanged += BuildForm;
        _canvas.NodesMoved += moved =>
        {
            if (_sprite == null || _ctx.Document is not { } doc) return;
            var before = StateMachineModel.From(_sprite);
            foreach (var (n, _) in moved) _model.Layout[n.Id] = n.Position;
            _model.Commit(doc, _sprite, before, "Move states");
        };
        _canvas.LinkRequested += r =>
        {
            if (r.To.Id == StateMachineModel.AnyId) return;
            string? from = r.From.Id == StateMachineModel.AnyId ? null : r.From.Id;
            Edit("Add transition", m => m.Transitions.Add(new StateMachineModel.Transition { From = from, To = r.To.Id }));
            var link = _canvas.Links.LastOrDefault(l => l.To.Id == r.To.Id && l.From.Id == r.From.Id);
            if (link != null) _canvas.Select(link);
        };
        _canvas.DeleteRequested += DeleteSelection;
        _canvas.GraphContextRequested += (g, node, link) =>
        {
            var menu = new MenuFlyout();
            var add = new MenuItem { Header = "Add state here" };
            add.Click += (_, _) => AddState(g);
            menu.Items.Add(add);
            if (node != null && node.Id != StateMachineModel.AnyId)
            {
                var entry = new MenuItem { Header = "Set as entry state" };
                entry.Click += (_, _) => SetEntry(node.Id);
                menu.Items.Add(entry);
            }
            menu.ShowAt(_canvas, true);
        };

        _liveTimer = Ui.Timers.Create(100, DispatcherPriority.Background, UpdateLive);
        ctx.Selection.Changed += Queue;
        ctx.DocumentChanged += Queue;
        ctx.SceneChanged += c => { if (c.Kind != SceneChangeKind.Properties || c.Node == _sprite) Queue(); };
        ctx.PlayStateChanged += () => { if (ctx.PlayState == PlayState.Editing) { _liveTimer.Stop(); ClearLive(); } else _liveTimer.Start(); };
        AttachedToVisualTree += (_, _) => { if (ctx.PlayState != PlayState.Editing) _liveTimer.Start(); };
        DetachedFromVisualTree += (_, _) => _liveTimer.Stop();
        _canvas.LayoutUpdated += (_, _) => { if (_fitPending && _canvas.Bounds.Width > 50 && _canvas.Nodes.Count > 0) { _fitPending = false; _canvas.FitToContent(); } };
        Rebuild();
    }

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; Rebuild(); }, DispatcherPriority.Background);
    }

    private static AnimatedSprite2D? Target(EditorContext ctx) =>
        ctx.Selection.Primary as AnimatedSprite2D ?? ctx.Selection.Primary?.FindChild<AnimatedSprite2D>();

    private void Rebuild()
    {
        var sprite = Target(_ctx) ?? (_sprite != null && _sprite.Tree != null && _ctx.Selection.Count == 0 ? _sprite : null);
        if (sprite != _sprite) _fitPending = true;
        _sprite = sprite;
        string? selNode = _canvas.SelectedNodes.FirstOrDefault()?.Id;
        int selLink = _canvas.SelectedLink != null ? _canvas.Links.IndexOf(_canvas.SelectedLink) : -1;
        _canvas.Nodes.Clear();
        _canvas.Links.Clear();
        _canvas.SelectedNodes.Clear();
        if (sprite == null)
        {
            _title.Text = "Select an AnimatedSprite2D";
            _canvas.EmptyText = "Select an AnimatedSprite2D to edit its animation state machine.";
            _model = new();
            _canvas.InvalidateVisual();
            BuildForm();
            return;
        }
        _canvas.EmptyText = "No states yet. Press + State, or From animations.";
        _title.Text = sprite.Name;
        _model = StateMachineModel.From(sprite);
        if (_model.States.Count > 0 && _model.States.Any(s => !_model.Layout.ContainsKey(s.Name))) FillMissingLayout(_model);

        string? entry = _model.States.FirstOrDefault()?.Name;
        foreach (var s in _model.States)
        {
            bool blend = s.BlendParam != null && s.Blend.Count > 0;
            var n = new GraphNode(s.Name, s.Name)
            {
                Position = _model.Layout.GetValueOrDefault(s.Name),
                Subtitle = blend ? $"blend · {s.BlendParam} ({s.Blend.Count})" : "▶ " + (s.Clip ?? s.Name),
                Accent = blend ? Style.Violet : s.Name == entry ? Style.Green : Style.Cyan,
                Badge = s.Name == entry ? "ENTRY" : blend ? "BLEND" : null,
                BadgeColor = s.Name == entry ? Style.Green : Style.Violet,
                Size = new Size(176, 58),
            };
            _canvas.Nodes.Add(n);
        }
        if (_model.States.Count > 0)
            _canvas.Nodes.Add(new GraphNode(StateMachineModel.AnyId, "Any state")
            {
                Position = _model.Layout.GetValueOrDefault(StateMachineModel.AnyId, new Point(60, 300)), Subtitle = "transitions from every state",
                Accent = Style.Amber, Dashed = true, Size = new Size(176, 58),
            });
        foreach (var t in _model.Transitions)
        {
            var from = _canvas.Nodes.FirstOrDefault(n => n.Id == (t.From ?? StateMachineModel.AnyId));
            var to = _canvas.Nodes.FirstOrDefault(n => n.Id == t.To);
            if (from == null || to == null) continue;
            var parts = t.Conditions.Select(StateMachineModel.ConditionText).ToList();
            if (t.Exit is { } ex) parts.Add($"exit ≥ {Style.F(ex)}");
            _canvas.Links.Add(new GraphLink(from, to) { Label = parts.Count > 0 ? string.Join(" · ", parts) : null, Tag = t, Color = t.From == null ? Style.Amber : null });
        }
        if (selNode != null && _canvas.Nodes.FirstOrDefault(n => n.Id == selNode) is { } sn) _canvas.SelectedNodes.Add(sn);
        else if (selLink >= 0 && selLink < _canvas.Links.Count) _canvas.Select(_canvas.Links[selLink]);
        _lastLive = null;
        UpdateLive();
        _canvas.InvalidateVisual();
        BuildForm();
    }

    private static void FillMissingLayout(StateMachineModel m)
    {
        if (m.Layout.Count == 0) { m.AutoLayout(); return; }
        double y = m.Layout.Values.Max(p => p.Y) + 130;
        double x = 60;
        foreach (var s in m.States.Where(s => !m.Layout.ContainsKey(s.Name))) { m.Layout[s.Name] = new Point(x, y); x += 240; }
        if (!m.Layout.ContainsKey(StateMachineModel.AnyId)) m.Layout[StateMachineModel.AnyId] = new Point(x, y);
    }

    /// <summary>Applies an edit to a fresh copy of the model and records it as one undo step.</summary>
    private void Edit(string name, Action<StateMachineModel> change, bool refit = false)
    {
        if (_sprite == null || _ctx.Document is not { } doc) return;
        var before = StateMachineModel.From(_sprite);
        var after = StateMachineModel.From(_sprite);
        if (after.States.Count > 0 && after.States.Any(s => !after.Layout.ContainsKey(s.Name))) FillMissingLayout(after);
        change(after);
        if (after.Commit(doc, _sprite, before, name)) { _fitPending |= refit; Rebuild(); }
    }

    private void AddState(Point? at)
    {
        if (_sprite == null) return;
        var center = at ?? _canvas.ToGraph(new Point(_canvas.Bounds.Width / 2 - 88, _canvas.Bounds.Height / 2 - 29));
        string? clip = _sprite.Animator.Library.Keys.FirstOrDefault();
        Edit("Add state", m =>
        {
            string name = m.UniqueStateName(clip != null && m.States.All(s => s.Name != clip) ? clip : "State");
            m.States.Add(new StateMachineModel.State { Name = name, Clip = clip });
            m.Layout[name] = new Point(Math.Round(center.X / 10) * 10, Math.Round(center.Y / 10) * 10);
        });
    }

    private void CreateFromAnimations()
    {
        if (_sprite == null) return;
        Edit("Create states", m =>
        {
            foreach (var a in _sprite.Animator.Library.Keys)
                if (m.States.All(s => s.Clip != a && s.Name != a)) m.States.Add(new StateMachineModel.State { Name = a, Clip = a });
            m.AutoLayout();
        }, refit: true);
    }

    private void SetEntry(string name) => Edit("Set entry state", m =>
    {
        var s = m.States.First(x => x.Name == name);
        m.States.Remove(s);
        m.States.Insert(0, s);
    });

    private void DeleteSelection()
    {
        if (_canvas.SelectedLink?.Tag is StateMachineModel.Transition t)
        {
            int index = _model.Transitions.IndexOf(t);
            Edit("Delete transition", m => m.Transitions.RemoveAt(index));
            return;
        }
        var names = _canvas.SelectedNodes.Select(n => n.Id).Where(id => id != StateMachineModel.AnyId).ToList();
        if (names.Count > 0) Edit(names.Count == 1 ? "Delete state" : "Delete states", m => { foreach (var n in names) m.RemoveState(n); });
    }

    // ------------------------------------------------------------------ live

    private void UpdateLive()
    {
        if (_sprite == null || _ctx.PlayState == PlayState.Editing || _ctx.PlayGame is not PlayGame { Tree: { } tree } || _ctx.Document is not { } doc)
        {
            _live.Child = new TextBlock { Text = "EDIT", FontFamily = Style.Display, FontWeight = FontWeight.Bold, FontSize = 9.5, LetterSpacing = 0.8, Foreground = Style.B(Style.Muted) };
            _live.Background = Style.B(Style.Muted, 0.14);
            _live.BorderBrush = Style.B(Style.Muted, 0.5);
            return;
        }
        AnimatedSprite2D? clone = null;
        try { clone = NodePaths.Resolve(tree.Root, NodePaths.Of(doc.Root, _sprite)) as AnimatedSprite2D; }
        catch (Exception) { }
        string? state = clone?.StateMachine?.CurrentState;
        _live.Child = new TextBlock { Text = "LIVE · " + (state ?? "—"), FontFamily = Style.Display, FontWeight = FontWeight.Bold, FontSize = 9.5, LetterSpacing = 0.8, Foreground = Style.B(Style.Amber) };
        _live.Background = Style.B(Style.Amber, 0.14);
        _live.BorderBrush = Style.B(Style.Amber, 0.5);
        foreach (var n in _canvas.Nodes)
        {
            n.Highlighted = n.Id == state;
            n.Progress = n.Id == state && clone != null ? clone.Animator.NormalizedTime : -1;
        }
        string? prev = clone?.StateMachine?.PreviousState;
        // The transition just taken: the direct link from the previous state, else the "any state" link.
        bool direct = _canvas.Links.Any(l => l.To.Id == state && l.From.Id == prev);
        foreach (var l in _canvas.Links)
            l.Highlighted = state != null && prev != null && l.To.Id == state && (l.From.Id == prev || (!direct && l.From.Id == StateMachineModel.AnyId));
        _lastLive = state;
        _lastPrev = prev;
        _canvas.InvalidateVisual();
    }

    private void ClearLive()
    {
        foreach (var n in _canvas.Nodes) { n.Highlighted = false; n.Progress = -1; }
        foreach (var l in _canvas.Links) l.Highlighted = false;
        UpdateLive();
        _canvas.InvalidateVisual();
    }

    // ------------------------------------------------------------------ side form

    private void BuildForm()
    {
        _form.Children.Clear();
        if (_sprite == null)
        {
            _form.Children.Add(Style.EmptyState(Icons.Graph, "No animated sprite", "The state machine belongs to an AnimatedSprite2D. Select one in the scene tree."));
            return;
        }
        var clips = _sprite.Animator.Library.Keys.ToList();
        if (_canvas.SelectedLink?.Tag is StateMachineModel.Transition tr) TransitionForm(tr);
        else if (_canvas.SelectedNodes.FirstOrDefault() is { } node && node.Id != StateMachineModel.AnyId && _model.States.FirstOrDefault(s => s.Name == node.Id) is { } st) StateForm(st, clips);
        else _form.Children.Add(new TextBlock { Text = "Select a state or a transition to edit it. Drag the ⊕ handle on a state's right edge onto another state to add a transition; right-click the canvas for more.", TextWrapping = TextWrapping.Wrap, Foreground = Style.B(Style.Muted), Margin = new Thickness(12, 12, 12, 4), FontSize = 12 });
        ParametersForm();
    }

    private static Grid Row(string label, Control editor)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("96,*"), Margin = new Thickness(12, 2, 12, 2) };
        g.Children.Add(Style.T(label, 12, Style.Muted));
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        return g;
    }

    private static TextBox Commitable(string text, Action<string> commit, bool mono = false)
    {
        var box = Style.Box(text, mono: mono);
        string last = text;
        void Do() { if ((box.Text ?? "") != last) { last = box.Text ?? ""; commit(last); } }
        box.LostFocus += (_, _) => Do();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Do(); };
        return box;
    }

    private void StateForm(StateMachineModel.State st, List<string> clips)
    {
        string name = st.Name;
        _form.Children.Add(Style.Section("State"));
        _form.Children.Add(Row("Name", Commitable(st.Name, v =>
        {
            v = v.Trim();
            if (v.Length > 0 && _model.States.All(s => s.Name != v)) { Edit("Rename state", m => m.RenameState(name, v)); if (_canvas.Nodes.FirstOrDefault(n => n.Id == v) is { } nn) _canvas.Select(nn); }
        })));
        var clip = Style.Combo(clips, st.Clip);
        clip.SelectionChanged += (_, _) => { if (clip.SelectedItem is string c && c != st.Clip) Edit("Set state clip", m => m.States.First(s => s.Name == name).Clip = c); };
        _form.Children.Add(Row("Clip", clip));
        _form.Children.Add(Row("Speed", Commitable(Style.F(st.Speed), v => { if (Style.TryParse(v, out var f)) Edit("Set state speed", m => m.States.First(s => s.Name == name).Speed = f); }, true)));
        _form.Children.Add(Row("Speed param", Commitable(st.SpeedParam ?? "", v => Edit("Set speed parameter", m => m.States.First(s => s.Name == name).SpeedParam = v.Trim().Length == 0 ? null : v.Trim()), true)));

        _form.Children.Add(Style.Section("Blend tree (1D)"));
        _form.Children.Add(Row("Parameter", Commitable(st.BlendParam ?? "", v => Edit("Set blend parameter", m =>
        {
            var s = m.States.First(x => x.Name == name);
            s.BlendParam = v.Trim().Length == 0 ? null : v.Trim();
            if (s.BlendParam != null && s.Blend.Count == 0 && s.Clip != null) s.Blend.Add((0, s.Clip));
        }), true)));
        for (int i = 0; i < st.Blend.Count; i++)
        {
            int idx = i;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("64,*,Auto"), Margin = new Thickness(12, 2, 8, 2) };
            var th = Commitable(Style.F(st.Blend[i].Threshold), v => { if (Style.TryParse(v, out var f)) Edit("Set blend threshold", m => { var s = m.States.First(x => x.Name == name); s.Blend[idx] = (f, s.Blend[idx].Clip); }); }, true);
            th.Margin = new Thickness(0, 0, 4, 0);
            g.Children.Add(th);
            var c = Style.Combo(clips, st.Blend[i].Clip);
            c.HorizontalAlignment = HorizontalAlignment.Stretch;
            c.SelectionChanged += (_, _) => { if (c.SelectedItem is string cc) Edit("Set blend clip", m => { var s = m.States.First(x => x.Name == name); s.Blend[idx] = (s.Blend[idx].Threshold, cc); }); };
            Grid.SetColumn(c, 1);
            g.Children.Add(c);
            var del = Style.IconButton(Icons.Close, "Remove entry", () => Edit("Remove blend entry", m => m.States.First(x => x.Name == name).Blend.RemoveAt(idx)));
            del.Classes.Add("small");
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            _form.Children.Add(g);
        }
        if (st.BlendParam != null)
        {
            var add = Style.LabelButton(Icons.Plus, "Entry", () => Edit("Add blend entry", m =>
            {
                var s = m.States.First(x => x.Name == name);
                s.Blend.Add((s.Blend.Count > 0 ? s.Blend.Max(b => b.Threshold) + 1 : 0, clips.FirstOrDefault() ?? s.Name));
            }));
            add.Margin = new Thickness(12, 4, 12, 0);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            _form.Children.Add(add);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 10, 12, 0) };
        if (_model.States.FirstOrDefault()?.Name != name) actions.Children.Add(Style.LabelButton(Icons.Entry, "Set as entry", () => SetEntry(name)));
        actions.Children.Add(Style.LabelButton(Icons.Trash, "Delete", () => Edit("Delete state", m => m.RemoveState(name))));
        _form.Children.Add(actions);
    }

    private void TransitionForm(StateMachineModel.Transition tr)
    {
        int index = _model.Transitions.IndexOf(tr);
        _form.Children.Add(Style.Section("Transition"));
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 2, 12, 6) };
        head.Children.Add(Style.Chip((tr.From ?? "ANY").ToUpperInvariant(), tr.From == null ? Style.Amber : Style.Cyan));
        head.Children.Add(Icons.Make(Icons.Arrow, 14, brush: Style.B(Style.Muted)));
        head.Children.Add(Style.Chip(tr.To.ToUpperInvariant(), Style.Cyan));
        _form.Children.Add(head);
        _form.Children.Add(Row("Exit time", Commitable(tr.Exit is { } e ? Style.F(e) : "", v =>
            Edit("Set exit time", m => m.Transitions[index].Exit = Style.TryParse(v, out var f) ? f : null), true)));
        var sync = new CheckBox { IsChecked = tr.Sync, Content = "Carry normalised time (sync feet)", FontSize = 12 };
        sync.IsCheckedChanged += (_, _) => Edit("Set sync", m => m.Transitions[index].Sync = sync.IsChecked == true);
        _form.Children.Add(Row("Sync", sync));

        _form.Children.Add(Style.Section("Conditions (all must hold)"));
        var paramNames = _model.Parameters.Select(p => p.Name).Union(_model.Transitions.SelectMany(t => t.Conditions).Select(c => c.Parameter)).Distinct().ToList();
        for (int i = 0; i < tr.Conditions.Count; i++)
        {
            int ci = i;
            var c = tr.Conditions[i];
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,84,52,Auto"), Margin = new Thickness(12, 2, 8, 2) };
            var p = Commitable(c.Parameter, v => Edit("Set condition", m => m.Transitions[index].Conditions[ci] = m.Transitions[index].Conditions[ci] with { Parameter = v.Trim() }), true);
            p.Margin = new Thickness(0, 0, 4, 0);
            g.Children.Add(p);
            var op = Style.Combo(Enum.GetNames<CompareOp>(), c.Op.ToString());
            op.SelectionChanged += (_, _) => { if (op.SelectedItem is string o) Edit("Set condition", m => m.Transitions[index].Conditions[ci] = m.Transitions[index].Conditions[ci] with { Op = Enum.Parse<CompareOp>(o) }); };
            Grid.SetColumn(op, 1);
            g.Children.Add(op);
            var val = Commitable(Style.F(c.Value), v => { if (Style.TryParse(v, out var f)) Edit("Set condition", m => m.Transitions[index].Conditions[ci] = m.Transitions[index].Conditions[ci] with { Value = f }); }, true);
            val.Margin = new Thickness(4, 0, 0, 0);
            val.IsEnabled = c.Op is CompareOp.Greater or CompareOp.Less or CompareOp.Equal or CompareOp.NotEqual;
            Grid.SetColumn(val, 2);
            g.Children.Add(val);
            var del = Style.IconButton(Icons.Close, "Remove condition", () => Edit("Remove condition", m => m.Transitions[index].Conditions.RemoveAt(ci)));
            del.Classes.Add("small");
            Grid.SetColumn(del, 3);
            g.Children.Add(del);
            _form.Children.Add(g);
        }
        var add = Style.LabelButton(Icons.Plus, "Condition", () => Edit("Add condition", m =>
            m.Transitions[index].Conditions.Add(new TransitionCondition(paramNames.FirstOrDefault() ?? "speed", CompareOp.Greater, 0))));
        add.Margin = new Thickness(12, 4, 12, 0);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        _form.Children.Add(add);
    }

    private void ParametersForm()
    {
        if (_model.States.Count == 0) return;
        _form.Children.Add(Style.Section("Parameters"));
        for (int i = 0; i < _model.Parameters.Count; i++)
        {
            int pi = i;
            var (n, v) = _model.Parameters[i];
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,64,Auto"), Margin = new Thickness(12, 2, 8, 2) };
            g.Children.Add(Style.MonoText(n, 11.5, Style.Text));
            var val = Commitable(Style.F(v), s => { if (Style.TryParse(s, out var f)) Edit("Set parameter", m => m.Parameters[pi] = (m.Parameters[pi].Name, f)); }, true);
            Grid.SetColumn(val, 1);
            g.Children.Add(val);
            var del = Style.IconButton(Icons.Close, "Remove parameter", () => Edit("Remove parameter", m => m.Parameters.RemoveAt(pi)));
            del.Classes.Add("small");
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            _form.Children.Add(g);
        }
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 4, 8, 10) };
        var name = Style.Box("", mono: true);
        name.Watermark = "new parameter";
        addRow.Children.Add(name);
        var add = Style.IconButton(Icons.Plus, "Add parameter (initial value 0)", () =>
        {
            string n = (name.Text ?? "").Trim();
            if (n.Length > 0 && _model.Parameters.All(p => p.Name != n)) Edit("Add parameter", m => m.Parameters.Add((n, 0)));
        });
        add.Classes.Add("small");
        Grid.SetColumn(add, 1);
        addRow.Children.Add(add);
        _form.Children.Add(addRow);
    }
}
