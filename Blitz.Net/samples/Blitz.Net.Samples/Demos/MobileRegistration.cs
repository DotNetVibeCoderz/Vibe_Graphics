using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.Mobile (touch controls and gestures).</summary>
public static partial class ModuleDemos
{
    static partial void RegisterMobile()
    {
        DemoCatalog.Register(new DemoInfo("touch", "Mobile", "Touch Controls & Gestures", "Kontrol Sentuh & Gestur",
            "Touch-first controls from Blitz.Net.Mobile drive a hover-bot: a floating virtual joystick with dead zone, JUMP and DASH buttons mapped to InputMap actions, and gestures on the free screen area. Every finger is drawn with its id. The mouse acts as a finger on desktop and in the browser; until you touch, a ghost plays the demo.",
            "Kontrol sentuh dari Blitz.Net.Mobile menggerakkan robot melayang: joystick virtual mengambang dengan dead zone, tombol JUMP dan DASH yang terhubung ke aksi InputMap, serta gestur di area layar yang kosong. Setiap jari digambar beserta id-nya. Di desktop dan browser, mouse berperan sebagai jari; sebelum Anda menyentuh, \"hantu\" memainkan demonya.",
            "Drag left side: joystick - JUMP/DASH buttons - Tap: ping - Double tap: shockwave - Hold: shield - Swipe: dash - Drag: pan - Pinch: zoom",
            "Seret sisi kiri: joystick - Tombol JUMP/DASH - Ketuk: ping - Ketuk dua kali: gelombang kejut - Tahan: perisai - Usap: dash - Seret: geser - Cubit: zoom",
            "TouchControlsDemo.cs", ["Virtual joystick", "Touch buttons", "Gestures", "Multi-touch", "Safe area", "DPI scaling"],
            () => new TouchControlsDemo()));
    }
}
