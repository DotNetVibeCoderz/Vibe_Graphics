using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;
using Blitz.Net.Graphics;
using Blitz.Net.Tilemaps;
using St = Blitz.Net.Editor.Tools.Ui.Style;
using Icons = Blitz.Net.Editor.Tools.Ui.Icons;

namespace Blitz.Net.Editor.AiAssets;

/// <summary>
/// The AI Assets editor plugin. <see cref="Register"/> once at editor start-up; it adds the <c>aiassets</c> panel
/// (center dock). Generation uses <see cref="ImageGeneratorFactory.FromEnvironmentOrOffline"/>, so the panel works
/// without keys (procedural placeholders) and switches to OpenAI / Azure images when BLITZ_IMAGE_* is set.
/// </summary>
public static class AiAssetsEditor
{
    public const string PanelId = "aiassets";
    private static bool _registered;

    /// <summary>The live view, once the panel has been shown.</summary>
    public static AiAssetsView? View { get; internal set; }

    /// <summary>Registers the panel (idempotent). Returns true, so it can initialise a static field.</summary>
    public static bool Register()
    {
        if (_registered) return true;
        _registered = true;
        EditorPlugins.Register(new AiAssetsPanel());
        return true;
    }

    /// <summary>Screenshot staging: shows the panel, generates four slime variations and selects the first.</summary>
    public static async Task StageScreenshotAsync(EditorContext ctx)
    {
        ctx.Host?.ShowPanel(PanelId);
        for (int i = 0; i < 30 && View == null; i++) await Task.Delay(100);
        if (View is not { } v) return;
        await Dispatcher.UIThread.InvokeAsync(() => v.Stage("green slime, big eyes", 4));
        await v.GenerateAsync();
        await Task.Delay(400);
    }
}

internal sealed class AiAssetsPanel : IEditorPanel
{
    public string Id => AiAssetsEditor.PanelId;
    public string Title => "AI Assets";
    public DockArea DefaultDock => DockArea.Center;

    public Control CreateControl(EditorContext context)
    {
        var v = new AiAssetsView(context);
        AiAssetsEditor.View = v;
        return v;
    }
}

/// <summary>One generated result: a preview, its pipeline stages, and how to save it into the project.</summary>
internal sealed record ResultItem(string Title, string Detail, Texture2D Preview, IReadOnlyList<ProcessingStage> Stages, Func<string, string, IReadOnlyList<string>> Save);

/// <summary>Draws a texture over a checkerboard with nearest-neighbour scaling (pixel art stays crisp).</summary>
internal sealed class PixelPreview : Control
{
    private Texture2D? _texture;
    private WriteableBitmap? _bitmap;

    public Texture2D? Texture
    {
        get => _texture;
        set { _texture = value; _bitmap = value == null ? null : St.ToBitmap(value); InvalidateVisual(); }
    }

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        St.Checker(ctx, r, 8);
        if (_bitmap == null || _texture == null) return;
        double k = Math.Min(r.Width / _texture.Width, r.Height / _texture.Height);
        if (k >= 1) k = Math.Floor(k);
        var size = new Size(_texture.Width * k, _texture.Height * k);
        var dest = new Rect(new Point((r.Width - size.Width) / 2, (r.Height - size.Height) / 2), size);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            ctx.DrawImage(_bitmap, new Rect(_bitmap.Size), dest);
    }
}

/// <summary>
/// The panel: inputs on the left (prompt, kind, style preset, size, variations, post-processing toggles), a preview
/// grid of results in the middle, and the selected result's pipeline stages along the bottom. "Add to project"
/// writes PNGs (plus atlas / animation / tileset JSON) under the project's <c>ai/</c> folder; the asset browser
/// picks them up through its file watcher.
/// </summary>
public sealed class AiAssetsView : Grid
{
    private static readonly (string Name, AssetStyle Style)[] StylePresets =
    [
        ("Pixel art 16-bit", AssetStyle.PixelArt16), ("Pixel art 32 top-down", AssetStyle.PixelArt32TopDown),
        ("Dark fantasy pixel", AssetStyle.DarkFantasy), ("Hand painted", AssetStyle.HandPainted), ("Flat vector", AssetStyle.FlatVector),
    ];
    private static readonly string[] Kinds = ["Sprite", "Icon", "Tileset (Blob47)", "Tileset (Edges16)", "Sprite sheet"];
    private static readonly string[] Sizes = ["16", "24", "32", "48", "64"];
    private static readonly string[] Palettes = ["Off", "Auto 8", "Auto 16", "PICO-8", "Sweetie 16", "Game Boy"];

    private readonly EditorContext _ctx;
    private readonly IImageGenerator _generator = ImageGeneratorFactory.FromEnvironmentOrOffline();
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64, Text = "green slime" };
    private readonly ComboBox _kind = St.Combo(Kinds, Kinds[0]);
    private readonly ComboBox _style = St.Combo(StylePresets.Select(s => s.Name), StylePresets[0].Name);
    private readonly ComboBox _size = St.Combo(Sizes, "32");
    private readonly ComboBox _palette = St.Combo(Palettes, "Auto 16");
    private readonly NumericUpDown _count = new() { Minimum = 1, Maximum = 8, Value = 4, Increment = 1, FormatString = "0", MinHeight = 26 };
    private readonly TextBox _animations = St.Box("idle, walk, attack");
    private readonly CheckBox _removeBg = new() { Content = "Remove background", IsChecked = true };
    private readonly CheckBox _crop = new() { Content = "Auto-crop + baseline", IsChecked = true };
    private readonly CheckBox _pixelate = new() { Content = "Pixelate (majority)", IsChecked = true };
    private readonly CheckBox _outline = new() { Content = "1 px outline", IsChecked = true };
    private readonly CheckBox _seamless = new() { Content = "Seamless fix (tiles)", IsChecked = true };
    private readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
    private readonly StackPanel _stages = new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(12, 6, 12, 10) };
    private readonly TextBlock _status = St.T("Ready", 12, St.Muted);
    private readonly Button _generate, _add;
    private readonly List<(ResultItem Item, Border Card)> _results = [];
    private ResultItem? _selected;
    private bool _busy;

    public AiAssetsView(EditorContext ctx)
    {
        _ctx = ctx;
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        ColumnDefinitions = new ColumnDefinitions("270,*");
        Background = St.B(St.Ink);

        // Toolbar
        _generate = St.LabelButton(Icons.Bolt, "Generate", () => _ = GenerateAsync(), "Generate with the current settings (Ctrl+Enter)", stroke: false);
        _generate.Classes.Add("accent");
        _add = St.LabelButton(Icons.Plus, "Add to project", AddSelected, "Save the selected result into the project's ai/ folder");
        _add.IsEnabled = false;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bar.Children.Add(St.Caption("AI Assets", 11, St.Amber));
        bar.Children.Add(St.Separator());
        bar.Children.Add(_generator.IsOffline ? St.Chip("OFFLINE · PROCEDURAL", St.Cyan) : St.Chip($"{_generator.Provider.ToUpperInvariant()} · {_generator.Model}", St.Amber));
        bar.Children.Add(St.Separator());
        bar.Children.Add(_generate);
        bar.Children.Add(_add);
        bar.Children.Add(St.Separator());
        bar.Children.Add(_status);
        var toolbar = St.Toolbar(bar);
        SetColumnSpan(toolbar, 2);
        Children.Add(toolbar);

        // Inputs
        var form = new StackPanel { Spacing = 6, Margin = new Thickness(12, 4, 12, 12) };
        void Field(string label, Control c) { form.Children.Add(St.T(label, 11.5, St.Muted)); c.HorizontalAlignment = HorizontalAlignment.Stretch; form.Children.Add(c); }
        _prompt.Watermark = "Describe the asset";
        var left = new StackPanel();
        left.Children.Add(St.Section("Prompt"));
        form.Children.Add(_prompt);
        Field("Kind", _kind);
        Field("Style preset", _style);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        var sizeBox = new StackPanel { Spacing = 4, Children = { St.T("Size (px)", 11.5, St.Muted), _size } };
        var countBox = new StackPanel { Spacing = 4, Children = { St.T("Variations", 11.5, St.Muted), _count } };
        _size.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(countBox, 2);
        row.Children.Add(sizeBox); row.Children.Add(countBox);
        form.Children.Add(row);
        Field("Animations (sprite sheet)", _animations);
        left.Children.Add(form);
        left.Children.Add(St.Section("Post-processing"));
        var post = new StackPanel { Spacing = 2, Margin = new Thickness(12, 2, 12, 8) };
        foreach (var cb in new[] { _removeBg, _crop, _pixelate, _outline, _seamless }) { cb.FontSize = 12.5; post.Children.Add(cb); }
        post.Children.Add(St.T("Palette", 11.5, St.Muted));
        _palette.HorizontalAlignment = HorizontalAlignment.Stretch;
        post.Children.Add(_palette);
        left.Children.Add(post);
        left.Children.Add(St.Section("Provider"));
        left.Children.Add(new TextBlock
        {
            Text = _generator.IsOffline
                ? "Offline procedural generator: deterministic placeholders, no key needed. Set BLITZ_IMAGE_PROVIDER, _API_KEY, _MODEL (and _ENDPOINT for Azure) to use real image models."
                : $"Using {_generator.Provider} model '{_generator.Model}' from BLITZ_IMAGE_* settings.",
            TextWrapping = TextWrapping.Wrap, Foreground = St.B(St.Muted), FontSize = 11.5, Margin = new Thickness(12, 2, 12, 12),
        });
        var leftBorder = new Border
        {
            Child = new ScrollViewer { Content = left }, Background = St.B(St.Panel), BorderBrush = St.B(St.Line), BorderThickness = new Thickness(0, 0, 1, 0),
        };
        SetRow(leftBorder, 1); SetRowSpan(leftBorder, 2);
        Children.Add(leftBorder);

        // Results
        var results = new ScrollViewer { Content = _grid };
        SetRow(results, 1); SetColumn(results, 1);
        Children.Add(results);
        ShowEmpty();

        var stagesHost = new StackPanel { Background = St.B(St.Panel) };
        stagesHost.Children.Add(St.Section("Pipeline stages", St.Chip("SELECTED", St.Cyan)));
        stagesHost.Children.Add(new ScrollViewer { Content = _stages, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var stagesBorder = new Border { Child = stagesHost, BorderBrush = St.B(St.Line), BorderThickness = new Thickness(0, 1, 0, 0) };
        SetRow(stagesBorder, 2); SetColumn(stagesBorder, 1);
        Children.Add(stagesBorder);

        KeyDown += (_, e) => { if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { _ = GenerateAsync(); e.Handled = true; } };
    }

    private void ShowEmpty()
    {
        _grid.Children.Clear();
        _grid.Children.Add(St.EmptyState(Icons.Bolt, "Nothing generated yet", "Describe a sprite, tileset or sprite sheet and press Generate. Results appear here with their pipeline stages."));
    }

    /// <summary>Sets the prompt and variation count (screenshot staging and scripting).</summary>
    public void Stage(string prompt, int variations)
    {
        _prompt.Text = prompt;
        _count.Value = variations;
    }

    private int SelectedSize => int.TryParse(_size.SelectedItem as string, out int s) ? s : 32;
    private AssetStyle SelectedStyle => StylePresets.FirstOrDefault(s => s.Name == _style.SelectedItem as string).Style ?? AssetStyle.PixelArt16;

    private (int Colors, Palette? Fixed) SelectedPalette => (_palette.SelectedItem as string) switch
    {
        "Auto 8" => (8, null), "Auto 16" => (16, null),
        "PICO-8" => (0, Palette.Pico8), "Sweetie 16" => (0, Palette.Sweetie16), "Game Boy" => (0, Palette.GameBoy),
        _ => (0, null),
    };

    private PostProcessOptions SpritePost(int size)
    {
        var (colors, fixedPal) = SelectedPalette;
        bool pixel = _pixelate.IsChecked == true;
        return new PostProcessOptions
        {
            Background = _removeBg.IsChecked == true ? BackgroundMode.Auto : BackgroundMode.None,
            Cleanup = _removeBg.IsChecked == true ? new AlphaCleanupOptions { Binary = pixel, Threshold = pixel ? (byte)96 : (byte)12, MinIslandArea = 4 } : null,
            Crop = _crop.IsChecked == true, SquareCanvas = _crop.IsChecked == true,
            TargetSize = size, Filter = pixel ? DownscaleFilter.Majority : DownscaleFilter.Average,
            PaletteSize = colors, FixedPalette = fixedPal,
            OutlineColor = _outline.IsChecked == true ? new Blitz.Net.Mathematics.Color(24, 18, 36) : null,
        };
    }

    /// <summary>Runs a generation with the current settings and shows the results.</summary>
    public async Task GenerateAsync()
    {
        if (_busy) return;
        string prompt = (_prompt.Text ?? "").Trim();
        if (prompt.Length == 0) { _status.Text = "Type a prompt first."; return; }
        _busy = true; _generate.IsEnabled = false;
        _status.Text = _generator.IsOffline ? "Generating…" : $"Asking {_generator.Provider}…";
        string kind = _kind.SelectedItem as string ?? Kinds[0];
        int size = SelectedSize, count = (int)(_count.Value ?? 1);
        var style = SelectedStyle;
        var post = SpritePost(size);
        var (colors, fixedPal) = SelectedPalette;
        bool seamless = _seamless.IsChecked == true;
        var anims = (_animations.Text ?? "idle").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var gen = new AiAssetGenerator(_generator, style);
            var items = await Task.Run(async () => await Produce(gen, kind, prompt, size, count, style, post, colors, fixedPal, seamless, anims));
            ShowResults(items);
            _status.Text = $"{items.Count} result(s) in {sw.Elapsed.TotalSeconds:0.0}s";
            _ctx.Log($"AI Assets: generated {items.Count} {kind.ToLowerInvariant()} result(s) for \"{prompt}\" with {_generator.Provider}.");
        }
        catch (Exception ex)
        {
            _status.Text = "Failed: " + ex.Message;
            _ctx.Log("AI Assets: " + ex.Message, Diagnostics.LogLevel.Error);
        }
        finally { _busy = false; _generate.IsEnabled = true; }
    }

    private static string Slug(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length > 32 ? slug[..32].TrimEnd('-') : slug.Length == 0 ? "asset" : slug;
    }

    private static async Task<List<ResultItem>> Produce(AiAssetGenerator gen, string kind, string prompt, int size, int count, AssetStyle style,
        PostProcessOptions post, int colors, Palette? fixedPal, bool seamless, string[] anims)
    {
        var items = new List<ResultItem>();
        string slug = Slug(prompt);
        if (kind.StartsWith("Tileset"))
        {
            var mode = kind.Contains("Edges16") ? AutoTileMode.Edges16 : AutoTileMode.Blob47;
            for (int i = 0; i < count; i++)
            {
                var t = await gen.GenerateTilesetAsync(prompt, style, new TilesetOptions
                {
                    TileSize = size, Mode = mode, PaletteSize = colors > 0 ? colors : (fixedPal == null ? 12 : 0), FixedPalette = fixedPal, Seed = i == 0 ? null : i * 101,
                    Columns = mode == AutoTileMode.Blob47 ? 8 : 4,
                });
                var stages = t.FillProcessing.Stages.Append(new ProcessingStage("terrain", t.Sheet)).ToList();
                if (!seamless) stages.RemoveAll(s => s.Name == AssetPostProcessor.Seamless);
                string name = $"{slug}-{mode.ToString().ToLowerInvariant()}{(i > 0 ? "-" + (i + 1) : "")}";
                items.Add(new ResultItem($"{mode} tileset", $"{TerrainComposer.TileCount(mode)} tiles · {size}px", t.Sheet, stages,
                    (root, _) => AssetExport.SaveTileset(t, Path.Combine(root, "ai", "tiles"), name)));
            }
        }
        else if (kind == "Sprite sheet")
        {
            var sheet = await gen.GenerateSpriteSheetAsync(prompt, anims, style, new SpriteSheetOptions
            {
                FrameSize = size, FramesPerAnimation = 6, PaletteSize = colors > 0 ? colors : 16, FixedPalette = fixedPal, OutlineColor = post.OutlineColor,
            });
            var stages = new List<ProcessingStage> { new("raw", sheet.Raw), new("keyed", sheet.Cleaned), new("atlas", sheet.Atlas.Texture) };
            items.Add(new ResultItem("Atlas", $"{sheet.Atlas.Regions.Count} frames · {(sheet.FramesDetected ? "alpha gaps" : "grid")}", sheet.Atlas.Texture, stages,
                (root, _) => AssetExport.SaveSpriteSheet(sheet, Path.Combine(root, "ai", "sheets"), slug)));
            foreach (var (name, frames) in sheet.Frames)
                items.Add(new ResultItem(name, $"{frames.Length} frames · {sheet.Animations[name].Loop}", frames[frames.Length / 2],
                    frames.Select((f, i) => new ProcessingStage($"{name} {i}", f)).ToList(),
                    (root, _) => AssetExport.SaveSpriteSheet(sheet, Path.Combine(root, "ai", "sheets"), slug)));
        }
        else
        {
            var s = await gen.GenerateSpriteAsync(prompt, style, new SpriteOptions { Size = size, Variations = count, Icon = kind == "Icon", PostProcess = post });
            // Variations share the pipeline; rebuild each one's stages from its raw image for the stage strip.
            for (int i = 0; i < s.Variations.Count; i++)
            {
                var stages = i == 0 ? s.Processing.Stages : AssetPostProcessor.Process(s.Variations[i], post).Stages;
                var img = s.Variations[i];
                string name = $"{slug}{(i > 0 ? "-" + (i + 1) : "")}";
                items.Add(new ResultItem($"{kind} {i + 1}", $"{img.Width}x{img.Height} · {Palette.CountColors(img)} colours", img, stages,
                    (root, _) => [AssetExport.SavePng(img, Path.Combine(root, "ai", "sprites", name + ".png"))]));
            }
        }
        return items;
    }

    private void ShowResults(List<ResultItem> items)
    {
        _grid.Children.Clear();
        _results.Clear();
        foreach (var item in items)
        {
            var preview = new PixelPreview { Texture = item.Preview, Width = 168, Height = 168 };
            var caption = new StackPanel { Spacing = 1, Margin = new Thickness(8, 6, 8, 8) };
            caption.Children.Add(St.T(item.Title, 12.5, St.Text, FontWeight.SemiBold));
            caption.Children.Add(St.MonoText(item.Detail, 10.5));
            var card = new Border
            {
                Child = new StackPanel { Children = { new Border { Child = preview, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(3), ClipToBounds = true }, caption } },
                Background = St.B(St.Panel), BorderBrush = St.B(St.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 12, 12), Cursor = new Cursor(StandardCursorType.Hand),
            };
            card.PointerPressed += (_, _) => Select(item);
            card.DoubleTapped += (_, _) => { Select(item); AddSelected(); };
            _grid.Children.Add(card);
            _results.Add((item, card));
        }
        if (items.Count > 0) Select(items[0]);
        else ShowEmpty();
    }

    private void Select(ResultItem item)
    {
        _selected = item;
        foreach (var (it, card) in _results)
        {
            bool on = it == item;
            card.BorderBrush = St.B(on ? St.Amber : St.Line);
            card.BorderThickness = new Thickness(on ? 2 : 1);
        }
        _add.IsEnabled = _ctx.Project != null;
        _stages.Children.Clear();
        for (int i = 0; i < item.Stages.Count; i++)
        {
            var s = item.Stages[i];
            var box = new StackPanel { Spacing = 3 };
            box.Children.Add(new Border { Child = new PixelPreview { Texture = s.Image, Width = 88, Height = 88 }, BorderBrush = St.B(St.Line), BorderThickness = new Thickness(1) });
            box.Children.Add(St.Caption(s.Name, 9.5, i == item.Stages.Count - 1 ? St.Amber : St.Muted));
            box.Children.Add(St.MonoText($"{s.Image.Width}x{s.Image.Height}", 10));
            _stages.Children.Add(box);
            if (i < item.Stages.Count - 1)
                _stages.Children.Add(new Border { Child = Icons.Make(Icons.Arrow, 14, brush: St.B(St.Cyan)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 30) });
        }
    }

    private void AddSelected()
    {
        if (_selected == null) return;
        if (_ctx.Project is not { } project) { _status.Text = "Open a project first."; return; }
        try
        {
            var files = _selected.Save(project.Root, _selected.Title);
            string first = project.ToAssetPath(files[0]);
            _status.Text = $"Added {first}" + (files.Count > 1 ? $" (+{files.Count - 1} file(s))" : "");
            _ctx.Host?.SetStatus("AI Assets: added " + first);
            _ctx.Log("AI Assets: wrote " + string.Join(", ", files.Select(project.ToAssetPath)));
        }
        catch (Exception ex) { _status.Text = "Save failed: " + ex.Message; }
    }
}
