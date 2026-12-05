using System.Numerics;
using Blitz.Net.Input;
using Blitz.Net.Mobile;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Mobile.Gallery;

/// <summary>
/// The gallery demos that play well on a touch screen, each with the touch controls it needs. Demos that are driven by
/// taps and drags get no overlay: the first finger already acts as the mouse. Shared by the Android and iOS apps.
/// </summary>
public static class MobileDemos
{
    /// <summary>One entry: a demo id plus an optional touch-controls factory.</summary>
    public sealed record Entry(string Id, Func<TouchControlsOverlay?> Controls, string TouchHint, string TouchHintId);

    public static readonly Entry[] All =
    [
        new("touch", () => null, "Joystick, buttons and gestures are built in", "Joystick, tombol dan gestur sudah tersedia"),
        new("platformer", Platformer, "Left thumb: run - JUMP - R: restart", "Jempol kiri: lari - JUMP - R: ulang"),
        new("animation", () => Pad(("JUMP", "jump", Keys.None), ("RUN", null, Keys.LeftShift)), "Left thumb: walk - JUMP - hold RUN", "Jempol kiri: jalan - JUMP - tahan RUN"),
        new("particles", () => null, "Tap anywhere: firework", "Ketuk di mana saja: kembang api"),
        new("lighting", () => Buttons(("B", Keys.B), ("S", Keys.S), ("L", Keys.L)), "Drag: lantern - B bloom - S shadows - L lights", "Seret: lentera - B bloom - S bayangan - L cahaya"),
        new("world", () => Pad(("+", null, Keys.E), ("-", null, Keys.Q)), "Left thumb: fly - +/-: zoom - tap: paint", "Jempol kiri: terbang - +/-: zoom - ketuk: lukis"),
        new("physics", () => Buttons(("BOX", Keys.D1), ("BALL", Keys.D2), ("R", Keys.R)), "Tap: spawn - BOX/BALL - R: reset", "Ketuk: munculkan - BOX/BALL - R: ulang"),
        new("ecs", () => Buttons(("ADD", Keys.Space)), "Hold: attract the swarm - ADD", "Tahan: tarik kawanan - ADD"),
        new("sprites", () => Buttons(("RESET", Keys.C)), "Hold: add sprites - RESET", "Tahan: tambah sprite - RESET"),
        new("audio", () => null, "Tap the pads and chips", "Ketuk pad dan chip"),
    ];

    /// <summary>The entries whose demo exists in this build.</summary>
    public static IEnumerable<(Entry Entry, DemoInfo Info)> Available()
    {
        foreach (var e in All)
            if (DemoCatalog.Find(e.Id) is { } info) yield return (e, info);
    }

    private static TouchControlsOverlay Platformer()
    {
        var o = new TouchControlsOverlay();
        // Platformers want digital left/right: a low threshold makes a light push run.
        o.Add(new VirtualJoystick { DigitalThreshold = 0.3f });
        o.Add(new TouchButton("JUMP", "jump") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(70, 70), Radius = 40 });
        o.Add(new TouchButton("R") { Key = Keys.R, Anchor = ControlAnchor.TopRight, Offset = new Vector2(36, 36), Radius = 20, Accent = TouchTheme.Cyan });
        o.GesturesEnabled = false;
        return o;
    }

    private static TouchControlsOverlay Pad(params (string Label, string? Action, Keys Key)[] buttons)
    {
        var o = new TouchControlsOverlay();
        o.Add(new VirtualJoystick());
        AddColumn(o, buttons);
        o.GesturesEnabled = false;
        return o;
    }

    private static TouchControlsOverlay Buttons(params (string Label, Keys Key)[] buttons)
    {
        var o = new TouchControlsOverlay();
        AddColumn(o, buttons.Select(b => (b.Label, (string?)null, b.Key)).ToArray());
        o.GesturesEnabled = false;
        return o;
    }

    private static void AddColumn(TouchControlsOverlay o, (string Label, string? Action, Keys Key)[] buttons)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            var (label, action, key) = buttons[i];
            o.Add(new TouchButton(label, action)
            {
                Key = key,
                Anchor = ControlAnchor.BottomRight,
                Offset = new Vector2(i % 2 == 0 ? 60 : 130, 60 + i / 2 * 76 + (i % 2) * 30),
                Radius = 30,
                Accent = i == 0 ? TouchTheme.Amber : TouchTheme.Cyan,
            });
        }
    }
}
