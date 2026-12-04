using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos for Blitz.Net.Audio and Blitz.Net.Networking.</summary>
public static partial class ModuleDemos
{
    static partial void RegisterAudioAndNetworking()
    {
        DemoCatalog.Register(new DemoInfo("audio", "Audio", "Audio Lab", "Lab Audio",
            "Procedural SFX pads, a chiptune step sequencer, a four-bus mixer with reverb and echo, a live FFT spectrum, an oscilloscope and a spatial emitter that pans and fades as it moves. Zero asset files.",
            "Pad SFX prosedural, step sequencer chiptune, mixer empat bus dengan reverb dan echo, spektrum FFT langsung, osiloskop, serta sumber suara spasial yang bergeser kiri-kanan dan meredup saat bergerak. Tanpa file aset.",
            "1-7/click: SFX · M: music · R: reverb · E: echo · Arrows: bus/volume · X: mute · Mouse: move the sound",
            "1-7/klik: SFX · M: musik · R: reverb · E: echo · Panah: bus/volume · X: bisu · Mouse: geser sumber suara",
            "AudioLabDemo.cs", ["SfxSynth", "Step sequencer", "Mixer buses", "Reverb/Delay", "FFT spectrum", "Spatial audio"],
            () => new AudioLabDemo(), RunsInBrowser: true));

        DemoCatalog.Register(new DemoInfo("netcode", "Networking", "Rollback Netcode", "Netcode Rollback",
            "Two peers play the same deterministic air-hockey duel over a simulated network with adjustable latency, jitter and loss. Watch each side predict, roll back and resimulate, while checksums prove both stay in sync.",
            "Dua peer memainkan duel air hockey deterministik yang sama lewat jaringan simulasi dengan latensi, jitter, dan packet loss yang bisa diatur. Lihat tiap sisi memprediksi, me-rollback, dan mensimulasikan ulang, sementara checksum membuktikan keduanya tetap sinkron.",
            "WASD: move (peer A) · P: network preset · 1/2: latency · 3/4: jitter · 5/6: loss · R: reset",
            "WASD: gerak (peer A) · P: preset jaringan · 1/2: latensi · 3/4: jitter · 5/6: loss · R: ulang",
            "RollbackDemo.cs", ["Rollback netcode", "Input prediction", "Loopback network", "Fixed-point sim", "Desync checks"],
            () => new RollbackDemo(), RunsInBrowser: true));
    }
}
