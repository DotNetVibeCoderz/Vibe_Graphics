using System.Numerics;

namespace Blitz.Net.ShaderGraph;

/// <summary>
/// Ready-made graphs (also the material set of the <c>shadergraph</c> gallery demo): dissolve, hologram, water,
/// lava and toon outline. They animate themselves from <c>input.time</c>; parameters tweak them at run time.
/// </summary>
public static class SampleGraphs
{
    public static IReadOnlyList<(string Name, Func<ShaderGraph> Create)> All { get; } =
    [
        ("Dissolve", Dissolve),
        ("Hologram", Hologram),
        ("Water", Water),
        ("Lava", Lava),
        ("Toon Outline", ToonOutline),
    ];

    /// <summary>Noise-driven dissolve with a glowing HDR edge; the threshold sweeps with time.</summary>
    public static ShaderGraph Dissolve()
    {
        var g = new ShaderGraph("dissolve") { Description = "Value noise cuts the sprite away; an HDR edge glows where it burns." };
        var uv = g.Add("input.uv");
        var noise = g.Add("noise.value");
        g.SetInput(noise, "Scale", 9);
        g.Connect(uv, "UV", noise, "UV");
        var detail = g.Add("noise.gradient");
        g.SetInput(detail, "Scale", 23);
        g.Connect(uv, "UV", detail, "UV");
        var mix = g.Add("math.lerp");
        g.Connect(noise, "Out", mix, "A");
        g.Connect(detail, "Out", mix, "B");
        g.SetInput(mix, "T", 0.3f);
        var time = g.Add("input.time");
        var speed = g.Add("param.float", ("Name", "speed"), ("Default", "1.25"));
        var t = g.Add("math.multiply");
        g.Connect(time, "Time", t, "A");
        g.Connect(speed, "Value", t, "B");
        var sin = g.Add("math.sin");
        g.Connect(t, "Out", sin, "In");
        var remap = g.Add("math.remap");
        g.Connect(sin, "Out", remap, "In");
        g.SetInput(remap, "InMin", -1); g.SetInput(remap, "InMax", 1); g.SetInput(remap, "OutMin", -0.05f); g.SetInput(remap, "OutMax", 1.02f);
        var edgeColor = g.Add("param.color", ("Name", "edge_color"), ("Default", "#FF7A1AFF"));
        var dissolve = g.Add("effect.dissolve");
        g.Connect(mix, "Out", dissolve, "Noise");
        g.Connect(remap, "Out", dissolve, "Threshold");
        g.Connect(edgeColor, "Value", dissolve, "EdgeColor");
        g.SetInput(dissolve, "EdgeWidth", 0.07f);
        g.SetInput(dissolve, "EdgeIntensity", 2.5f);
        var o = g.Add("output");
        g.Connect(dissolve, "Color", o, "Color");
        g.Connect(dissolve, "Alpha", o, "Alpha");
        g.Connect(dissolve, "Emission", o, "Emission");
        Layout(g);
        return g;
    }

    /// <summary>Desaturated, tinted sprite with rolling scanlines, flicker and a cyan glow.</summary>
    public static ShaderGraph Hologram()
    {
        var g = new ShaderGraph("hologram") { Description = "Cyan scanlines, a little flicker and a sideways glitch." };
        var uv = g.Add("input.uv");
        var time = g.Add("input.time");
        var split = g.Add("vector.split");
        g.Connect(uv, "UV", split, "In");
        // Glitch: a horizontal offset per band that jumps a few times per second.
        var band = g.Add("vector.combine");
        g.Connect(split, "Y", band, "X");
        g.Connect(time, "Time", band, "Y");
        var bandScale = g.Add("uv.tilingOffset");
        g.Connect(band, "RG", bandScale, "UV");
        g.SetInput(bandScale, "Tiling", new Vector4(14, 7, 0, 0));
        var glitchNoise = g.Add("noise.value");
        g.Connect(bandScale, "UV", glitchNoise, "UV");
        g.SetInput(glitchNoise, "Scale", 1);
        var glitchMask = g.Add("math.step");
        g.SetInput(glitchMask, "Edge", 0.82f);
        g.Connect(glitchNoise, "Out", glitchMask, "X");
        var glitchAmt = g.Add("math.multiply");
        g.Connect(glitchMask, "Out", glitchAmt, "A");
        g.SetInput(glitchAmt, "B", 0.05f);
        var offset = g.Add("vector.combine");
        g.Connect(glitchAmt, "Out", offset, "X");
        var shifted = g.Add("math.add");
        g.Connect(uv, "UV", shifted, "A");
        g.Connect(offset, "RG", shifted, "B");
        var tex = g.Add("texture.base");
        g.Connect(shifted, "Out", tex, "UV");
        // Scanlines.
        var lines = g.Add("math.multiply");
        g.Connect(split, "Y", lines, "A");
        g.SetInput(lines, "B", 90);
        var roll = g.Add("math.multiply");
        g.Connect(time, "Time", roll, "A");
        g.SetInput(roll, "B", 7);
        var phase = g.Add("math.add");
        g.Connect(lines, "Out", phase, "A");
        g.Connect(roll, "Out", phase, "B");
        var sin = g.Add("math.sin");
        g.Connect(phase, "Out", sin, "In");
        var scan = g.Add("math.remap");
        g.Connect(sin, "Out", scan, "In");
        g.SetInput(scan, "InMin", -1); g.SetInput(scan, "InMax", 1); g.SetInput(scan, "OutMin", 0.35f); g.SetInput(scan, "OutMax", 1f);
        var tint = g.Add("param.color", ("Name", "tint"), ("Default", "#5EE6D0FF"));
        var gray = g.Add("color.saturation");
        g.Connect(tex, "RGB", gray, "Color");
        g.SetInput(gray, "Amount", 0.15f);
        var col = g.Add("math.multiply");
        g.Connect(gray, "Out", col, "A");
        g.Connect(tint, "Value", col, "B");
        var alpha = g.Add("math.multiply");
        g.Connect(tex, "Alpha", alpha, "A");
        g.Connect(scan, "Out", alpha, "B");
        var glow = g.Add("math.multiply");
        g.Connect(col, "Out", glow, "A");
        g.Connect(alpha, "Out", glow, "B");
        var glowAmt = g.Add("math.multiply");
        g.Connect(glow, "Out", glowAmt, "A");
        g.SetInput(glowAmt, "B", 0.55f);
        var o = g.Add("output");
        g.Connect(col, "Out", o, "Color");
        g.Connect(alpha, "Out", o, "Alpha");
        g.Connect(glowAmt, "Out", o, "Emission");
        Layout(g);
        return g;
    }

    /// <summary>Noise-distorted sprite under a blue tint, with animated voronoi caustics.</summary>
    public static ShaderGraph Water()
    {
        var g = new ShaderGraph("water") { Description = "Distortion from two drifting noises plus voronoi caustics." };
        var uv = g.Add("input.uv");
        var time = g.Add("input.time");
        var drift = g.Add("math.multiply");
        g.Connect(time, "Time", drift, "A");
        g.SetInput(drift, "B", 0.18f);
        var moved = g.Add("math.add");
        g.Connect(uv, "UV", moved, "A");
        g.Connect(drift, "Out", moved, "B");
        var n1 = g.Add("noise.gradient");
        g.Connect(moved, "Out", n1, "UV");
        g.SetInput(n1, "Scale", 4);
        var back = g.Add("math.subtract");
        g.Connect(uv, "UV", back, "A");
        g.Connect(drift, "Out", back, "B");
        var n2 = g.Add("noise.gradient");
        g.Connect(back, "Out", n2, "UV");
        g.SetInput(n2, "Scale", 5);
        var off = g.Add("vector.combine");
        g.Connect(n1, "Out", off, "X");
        g.Connect(n2, "Out", off, "Y");
        var distort = g.Add("effect.distortion");
        g.Connect(off, "RG", distort, "Offset");
        g.SetInput(distort, "Strength", 0.035f);
        var tex = g.Add("texture.base");
        g.Connect(distort, "UV", tex, "UV");
        var tint = g.Add("param.color", ("Name", "tint"), ("Default", "#3F9DFFFF"));
        var tinted = g.Add("math.lerp");
        g.Connect(tex, "RGB", tinted, "A");
        g.Connect(tint, "Value", tinted, "B");
        g.SetInput(tinted, "T", 0.45f);
        var cuv = g.Add("math.add");
        g.Connect(distort, "UV", cuv, "A");
        g.Connect(drift, "Out", cuv, "B");
        var vor = g.Add("noise.voronoi");
        g.Connect(cuv, "Out", vor, "UV");
        g.SetInput(vor, "Scale", 7);
        var inv = g.Add("math.oneMinus");
        g.Connect(vor, "Distance", inv, "In");
        var sharp = g.Add("math.pow");
        g.Connect(inv, "Out", sharp, "A");
        g.SetInput(sharp, "B", 7);
        var caustic = g.Add("math.multiply");
        g.Connect(sharp, "Out", caustic, "A");
        g.SetInput(caustic, "B", new Vector4(0.7f, 0.95f, 1.2f, 0));
        var masked = g.Add("math.multiply");
        g.Connect(caustic, "Out", masked, "A");
        g.Connect(tex, "Alpha", masked, "B");
        var o = g.Add("output");
        g.Connect(tinted, "Out", o, "Color");
        g.Connect(tex, "Alpha", o, "Alpha");
        g.Connect(masked, "Out", o, "Emission");
        Layout(g);
        return g;
    }

    /// <summary>Twirling gradient noise through a fire ramp, the hottest parts emitting HDR light.</summary>
    public static ShaderGraph Lava()
    {
        var g = new ShaderGraph("lava") { Description = "Slow twirling noise through a black-red-orange-white ramp; hot spots bloom." };
        var uv = g.Add("input.uv");
        var time = g.Add("input.time");
        var flow = g.Add("math.multiply");
        g.Connect(time, "Time", flow, "A");
        g.SetInput(flow, "B", 0.6f);
        var twirl = g.Add("uv.twirl");
        g.Connect(uv, "UV", twirl, "UV");
        g.Connect(flow, "Out", twirl, "Strength");
        var tile = g.Add("uv.tilingOffset");
        g.Connect(twirl, "UV", tile, "UV");
        g.SetInput(tile, "Tiling", new Vector4(1, 1, 0, 0));
        var down = g.Add("math.multiply");
        g.Connect(time, "Time", down, "A");
        g.SetInput(down, "B", 0.07f);
        var offset = g.Add("vector.combine");
        g.Connect(down, "Out", offset, "Y");
        g.Connect(offset, "RG", tile, "Offset");
        var n = g.Add("noise.gradient");
        g.Connect(tile, "UV", n, "UV");
        g.SetInput(n, "Scale", 5);
        var cells = g.Add("noise.voronoi");
        g.Connect(tile, "UV", cells, "UV");
        g.SetInput(cells, "Scale", 4);
        var crust = g.Add("math.smoothstep");
        g.SetInput(crust, "Edge0", 0.05f);
        g.SetInput(crust, "Edge1", 0.45f);
        g.Connect(cells, "Distance", crust, "X");
        var heat = g.Add("math.multiply");
        g.Connect(n, "Out", heat, "A");
        g.Connect(crust, "Out", heat, "B");
        var boost = g.Add("math.multiply");
        g.Connect(heat, "Out", boost, "A");
        g.SetInput(boost, "B", 1.35f);
        var ramp = g.Add("color.ramp", ("Gradient", "0:#140000FF, 0.35:#6A0A00FF, 0.6:#E03A00FF, 0.8:#FFA020FF, 1:#FFF2C0FF"));
        g.Connect(boost, "Out", ramp, "T");
        var hot = g.Add("math.pow");
        g.Connect(boost, "Out", hot, "A");
        g.SetInput(hot, "B", 4);
        var glow = g.Add("param.float", ("Name", "glow"), ("Default", "0.7"));
        var e1 = g.Add("math.multiply");
        g.Connect(hot, "Out", e1, "A");
        g.Connect(glow, "Value", e1, "B");
        var emission = g.Add("math.multiply");
        g.Connect(ramp, "RGB", emission, "A");
        g.Connect(e1, "Out", emission, "B");
        var tex = g.Add("texture.base");
        var e2 = g.Add("math.multiply");
        g.Connect(emission, "Out", e2, "A");
        g.Connect(tex, "Alpha", e2, "B");
        var o = g.Add("output");
        g.Connect(ramp, "RGB", o, "Color");
        g.Connect(tex, "Alpha", o, "Alpha");
        g.Connect(e2, "Out", o, "Emission");
        Layout(g);
        return g;
    }

    /// <summary>Posterized (cel) shading with a pulsing amber outline from the sprite's alpha.</summary>
    public static ShaderGraph ToonOutline()
    {
        var g = new ShaderGraph("toon_outline") { Description = "Cel-shaded colors and an outline traced from alpha that pulses." };
        var thickness = g.Add("param.float", ("Name", "thickness"), ("Default", "2"));
        var color = g.Add("param.color", ("Name", "outline_color"), ("Default", "#FFC400FF"));
        var outline = g.Add("effect.outline");
        g.Connect(thickness, "Value", outline, "Thickness");
        g.Connect(color, "Value", outline, "OutlineColor");
        var split = g.Add("vector.split");
        g.Connect(outline, "Color", split, "In");
        var poster = g.Add("color.posterize");
        g.Connect(outline, "Color", poster, "In");
        g.SetInput(poster, "Steps", 4);
        var sat = g.Add("color.saturation");
        g.Connect(poster, "Out", sat, "Color");
        g.SetInput(sat, "Amount", 1.35f);
        var time = g.Add("input.time");
        var t = g.Add("math.multiply");
        g.Connect(time, "Time", t, "A");
        g.SetInput(t, "B", 4);
        var sin = g.Add("math.sin");
        g.Connect(t, "Out", sin, "In");
        var pulse = g.Add("math.remap");
        g.Connect(sin, "Out", pulse, "In");
        g.SetInput(pulse, "InMin", -1); g.SetInput(pulse, "InMax", 1); g.SetInput(pulse, "OutMin", 0.4f); g.SetInput(pulse, "OutMax", 1.6f);
        var glow = g.Add("math.multiply");
        g.Connect(outline, "Mask", glow, "A");
        g.Connect(pulse, "Out", glow, "B");
        var emission = g.Add("math.multiply");
        g.Connect(color, "Value", emission, "A");
        g.Connect(glow, "Out", emission, "B");
        var o = g.Add("output");
        g.Connect(sat, "Out", o, "Color");
        g.Connect(split, "W", o, "Alpha");
        g.Connect(emission, "Out", o, "Emission");
        Layout(g);
        return g;
    }

    /// <summary>
    /// Arranges nodes left to right by their depth from the output (columns), stacked in id order. Used for graphs
    /// built in code; the editor saves real positions.
    /// </summary>
    public static void Layout(ShaderGraph g, float columnWidth = 230, float rowHeight = 120)
    {
        var depth = g.Nodes.ToDictionary(n => n.Id, _ => 0);
        // Longest path to the output: relax over links (the graph is a DAG; |V| passes are enough).
        for (int pass = 0; pass < g.Nodes.Count; pass++)
        {
            bool changed = false;
            foreach (var l in g.Links)
                if (depth.TryGetValue(l.FromNode, out int d) && depth.TryGetValue(l.ToNode, out int t) && d < t + 1)
                { depth[l.FromNode] = t + 1; changed = true; }
            if (!changed) break;
        }
        int max = depth.Count > 0 ? depth.Values.Max() : 0;
        foreach (var col in g.Nodes.GroupBy(n => depth[n.Id]))
        {
            // Stack by estimated height (header plus 22 px per port row, as the editor canvas draws them).
            float y = 0;
            foreach (var n in col.OrderBy(n => n.Id))
            {
                n.Position = new Vector2((max - col.Key) * columnWidth, y);
                int rows = n.Definition is { } d ? Math.Max(d.Inputs.Count, d.Outputs.Count) : 1;
                y += Math.Max(rowHeight * 0.5f, 44 + rows * 22) + 24;
            }
        }
        g.NotifyChanged();
    }
}
