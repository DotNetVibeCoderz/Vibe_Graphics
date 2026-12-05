using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Diagnostics;
using Blitz.Net.Scene;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class ConsolePanelFactory(ConsoleSink sink, ScriptHost scripts) : IEditorPanel
{
    public string Id => "console";
    public string Title => "Console";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new ConsolePanel(context, sink, scripts);
}

/// <summary>Collects engine log entries (from any thread) and hands them to the UI in batches.</summary>
internal sealed class ConsoleSink : ILogSink
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _pending = [];
    private bool _posted;

    public ObservableCollection<LogEntry> Entries { get; } = [];
    public int Limit { get; set; } = 5000;

    public void Write(in LogEntry entry)
    {
        lock (_gate)
        {
            _pending.Add(entry);
            if (_posted) return;
            _posted = true;
        }
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
    }

    private void Flush()
    {
        LogEntry[] batch;
        lock (_gate) { batch = [.. _pending]; _pending.Clear(); _posted = false; }
        foreach (var e in batch) Entries.Add(e);
        while (Entries.Count > Limit) Entries.RemoveAt(0);
        Flushed?.Invoke();
    }

    public event Action? Flushed;
    public void Clear() => Entries.Clear();
}

/// <summary>Globals visible to console snippets.</summary>
public sealed class ScriptGlobals
{
    /// <summary>The play-mode game while playing, else the editor viewport's game.</summary>
    public Game? Game { get; internal set; }
    /// <summary>The scene tree of <see cref="Game"/> (play mode) or of the edited document.</summary>
    public SceneTree? Scene { get; internal set; }
    /// <summary>Selected nodes in the editor.</summary>
    public IReadOnlyList<Node> Selection { get; internal set; } = [];
    /// <summary>The editor context, for plugin-style automation.</summary>
    public EditorContext? Editor { get; internal set; }
    /// <summary>Writes a line to the console.</summary>
    public void print(object? value) => Log.Info(value?.ToString() ?? "null", "script");
}

/// <summary>
/// Evaluates C# snippets with Roslyn scripting. State carries over between snippets (variables, usings).
/// Compilation runs on a background thread; execution runs on the UI thread, where the game lives.
/// </summary>
internal sealed class ScriptHost(EditorContext ctx)
{
    private ScriptState<object>? _state;
    private readonly ScriptGlobals _globals = new();
    private ScriptOptions? _options;

    private ScriptOptions Options => _options ??= ScriptOptions.Default
        .WithReferences(typeof(Game).Assembly, typeof(EditorContext).Assembly, typeof(Vector2).Assembly, typeof(Enumerable).Assembly, typeof(ScriptGlobals).Assembly)
        .WithImports("System", "System.Linq", "System.Numerics", "System.Collections.Generic", "Blitz.Net", "Blitz.Net.Scene", "Blitz.Net.Graphics", "Blitz.Net.Mathematics", "Blitz.Net.Editor");

    /// <summary>Compiles a trivial script in the background so the first real snippet is fast.</summary>
    public void WarmUp() => Task.Run(() =>
    {
        try { CSharpScript.Create("1+1", Options, typeof(ScriptGlobals)).Compile(); } catch { }
    });

    public async Task<(bool Ok, string Text)> RunAsync(string code)
    {
        _globals.Game = ctx.PlayGame ?? ctx.ViewportGame;
        _globals.Scene = ctx.PlayGame?.Scene ?? ctx.Document?.Tree;
        _globals.Selection = ctx.Selection.Nodes.ToList();
        _globals.Editor = ctx;
        try
        {
            var script = _state == null ? CSharpScript.Create(code, Options, typeof(ScriptGlobals)) : _state.Script.ContinueWith(code, Options);
            var diags = await Task.Run(() => script.Compile());
            var errors = diags.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0) return (false, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
            _state = _state == null ? await script.RunAsync(_globals) : await script.RunFromAsync(_state);
            // Snippets may change nodes directly (not undoable); let views refresh.
            ctx.Document?.NotifyChanged(SceneChangeKind.Properties, null);
            if (_state.Exception != null) return (false, _state.Exception.Message);
            return (true, Describe(_state.ReturnValue));
        }
        catch (CompilationErrorException ex) { return (false, string.Join(Environment.NewLine, ex.Diagnostics)); }
        catch (Exception ex) { return (false, ex.GetType().Name + ": " + ex.Message); }
    }

    public void Reset() => _state = null;

    private static string Describe(object? v) => v switch
    {
        null => "",
        string s => "\"" + s + "\"",
        Node n => n.ToString(),
        System.Collections.IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Take(20).Select(x => x?.ToString() ?? "null")) + "]",
        _ => v.ToString() ?? "",
    };
}

/// <summary>
/// The console: the engine log (levels, categories, filters) plus a C# prompt evaluated against the running
/// game with Roslyn scripting. Up/Down walk the history.
/// </summary>
internal sealed class ConsolePanel : DockPanel
{
    private readonly ConsoleSink _sink;
    private readonly ScriptHost _scripts;
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly ObservableCollection<LogEntry> _view = [];
    private readonly ToggleButton _info, _warn, _error;
    private readonly TextBox _search = new() { Watermark = "Filter", Width = 180 };
    private readonly TextBox _input = new() { Classes = { "mono" }, Watermark = "C#  ·  Game, Scene and Selection are in scope  ·  Enter runs, ↑ ↓ history" };
    private readonly List<string> _history = [];
    private int _historyIndex;

    public ConsolePanel(EditorContext ctx, ConsoleSink sink, ScriptHost scripts)
    {
        _sink = sink;
        _scripts = scripts;
        _info = LevelToggle("Info", Ui.Muted);
        _warn = LevelToggle("Warnings", Ui.Amber);
        _error = LevelToggle("Errors", Ui.Coral);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 6) };
        bar.Children.Add(_info); bar.Children.Add(_warn); bar.Children.Add(_error);
        bar.Children.Add(Ui.Separator());
        _search.InnerLeftContent = new Border { Padding = new Thickness(6, 0, 0, 0), Child = Icons.Make(Icons.Search, 13, brush: Ui.B(Ui.Dim)) };
        bar.Children.Add(_search);
        var clear = Ui.IconButton(Icons.Clear, "Clear console", () => { _sink.Clear(); Refilter(); });
        bar.Children.Add(clear);
        var reset = new Button { Content = "Reset script state", Padding = new Thickness(8, 2), FontSize = 11.5 };
        reset.Click += (_, _) => { _scripts.Reset(); Log.Info("Script state cleared.", "script"); };
        bar.Children.Add(reset);
        var barBorder = new Border { Child = bar, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(barBorder, Dock.Top);
        Children.Add(barBorder);

        var prompt = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(8, 6, 8, 8) };
        var chevron = new TextBlock { Text = "›", FontFamily = Ui.Mono, FontSize = 16, Foreground = Ui.B(Ui.Cyan), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 2) };
        prompt.Children.Add(chevron);
        Grid.SetColumn(_input, 1);
        prompt.Children.Add(_input);
        var promptBorder = new Border { Child = prompt, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 1, 0, 0), Background = Ui.B(Ui.Ink) };
        SetDock(promptBorder, Dock.Bottom);
        Children.Add(promptBorder);

        _list.ItemsSource = _view;
        _list.ItemTemplate = new FuncDataTemplate<LogEntry>((e, _) => Line(e), supportsRecycling: false);
        Children.Add(_list);

        _info.IsCheckedChanged += (_, _) => Refilter();
        _warn.IsCheckedChanged += (_, _) => Refilter();
        _error.IsCheckedChanged += (_, _) => Refilter();
        _search.TextChanged += (_, _) => Refilter();
        sink.Entries.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems != null)
                foreach (LogEntry entry in e.NewItems) { if (Passes(entry)) _view.Add(entry); }
            else Refilter();
            UpdateCounts();
        };
        sink.Flushed += () => { if (_view.Count > 0) _list.ScrollIntoView(_view.Count - 1); };
        _input.KeyDown += OnInputKey;
        Refilter();
    }

    private static ToggleButton LevelToggle(string text, Color color)
    {
        var t = new ToggleButton { IsChecked = true, Padding = new Thickness(8, 2), MinHeight = 24 };
        t.Tag = (text, color);
        return t;
    }

    private void UpdateCounts()
    {
        int info = 0, warn = 0, err = 0;
        foreach (var e in _sink.Entries)
        {
            if (e.Level >= LogLevel.Error) err++;
            else if (e.Level == LogLevel.Warning) warn++;
            else info++;
        }
        SetToggle(_info, info); SetToggle(_warn, warn); SetToggle(_error, err);
    }

    private static void SetToggle(ToggleButton t, int count)
    {
        var (text, color) = ((string, Color))t.Tag!;
        var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Ui.B(color), VerticalAlignment = VerticalAlignment.Center };
        t.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, new TextBlock { Text = text, FontSize = 12 }, new TextBlock { Text = count.ToString(), FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.B(Ui.Muted), VerticalAlignment = VerticalAlignment.Center } } };
    }

    private bool Passes(LogEntry e)
    {
        bool level = e.Level >= LogLevel.Error ? _error.IsChecked == true : e.Level == LogLevel.Warning ? _warn.IsChecked == true : _info.IsChecked == true;
        if (!level) return false;
        string q = _search.Text?.Trim() ?? "";
        return q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void Refilter()
    {
        _view.Clear();
        foreach (var e in _sink.Entries) if (Passes(e)) _view.Add(e);
        UpdateCounts();
        if (_view.Count > 0) _list.ScrollIntoView(_view.Count - 1);
    }

    private static Control Line(LogEntry e)
    {
        var (color, glyph) = e.Level switch
        {
            LogLevel.Error => (Ui.Coral, "ERR"),
            LogLevel.Warning => (Ui.Amber, "WRN"),
            LogLevel.Debug or LogLevel.Trace => (Ui.Dim, "DBG"),
            _ => (Ui.Muted, "INF"),
        };
        bool code = e.Category is "script" or "watch" or "input";
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("62,34,64,*"), Margin = new Thickness(8, 1) };
        g.Children.Add(new TextBlock { Text = e.Timestamp.ToString("HH:mm:ss"), FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.B(Ui.Dim), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var lv = new TextBlock { Text = glyph, FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 10, Foreground = Ui.B(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        Grid.SetColumn(lv, 1);
        g.Children.Add(lv);
        var cat = new TextBlock { Text = e.Category, FontFamily = Ui.Mono, FontSize = 10.5, Foreground = Ui.B(e.Category == "script" || e.Category == "input" ? Ui.Cyan : Ui.Violet), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(cat, 2);
        g.Children.Add(cat);
        var msg = new SelectableTextBlock
        {
            Text = e.Message, TextWrapping = TextWrapping.Wrap, FontSize = code ? 11.5 : 12,
            FontFamily = code ? Ui.Mono : Ui.Body,
            Foreground = Ui.B(e.Level >= LogLevel.Warning ? color : e.Category == "input" ? Ui.Text : e.Category == "script" ? Ui.Cyan : Ui.Text),
        };
        Grid.SetColumn(msg, 3);
        g.Children.Add(msg);
        return g;
    }

    private async void OnInputKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up && _history.Count > 0)
        {
            _historyIndex = Math.Max(0, _historyIndex - 1);
            _input.Text = _history[_historyIndex];
            _input.CaretIndex = _input.Text.Length;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Down && _history.Count > 0)
        {
            _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
            _input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
            _input.CaretIndex = _input.Text?.Length ?? 0;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        string code = _input.Text?.Trim() ?? "";
        if (code.Length == 0) return;
        await RunAsync(code);
    }

    /// <summary>Runs a snippet as if typed at the prompt.</summary>
    public async Task RunAsync(string code)
    {
        _history.Add(code);
        _historyIndex = _history.Count;
        _input.Text = "";
        Log.Write(LogLevel.Info, "input", code);
        var (ok, text) = await _scripts.RunAsync(code);
        if (!ok) Log.Write(LogLevel.Error, "script", text);
        else if (text.Length > 0) Log.Write(LogLevel.Info, "script", "= " + text);
    }
}
