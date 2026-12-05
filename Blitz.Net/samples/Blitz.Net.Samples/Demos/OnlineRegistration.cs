using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos for Blitz.Net.Online (lobbies, quick-match, NAT punch-through, encryption).</summary>
public static partial class ModuleDemos
{
    static partial void RegisterOnlineServices()
    {
        DemoCatalog.Register(new DemoInfo("online", "Networking", "Online Services", "Layanan Online",
            "An in-process master server and three players behind simulated home routers. Ada hosts a lobby, Bob and Cyd find it with a filtered search, chat, ready up and join. At start, Ada and Bob punch a direct UDP hole, while Cyd's symmetric NAT forces a relay fallback. The game session is encrypted with ECDH + AES-GCM and shrugs off an attacker's tampered and replayed packets. Four bots meanwhile meet through Elo quick-match as their search windows widen.",
            "Master server di dalam proses dan tiga pemain di balik router rumahan simulasi. Ada membuat lobby, Bob dan Cyd menemukannya lewat pencarian berfilter, mengobrol, menyatakan siap, lalu bergabung. Saat mulai, Ada dan Bob menembus NAT secara langsung (UDP hole punching), sedangkan NAT simetris milik Cyd memaksa jalur relay. Sesi game dienkripsi dengan ECDH + AES-GCM dan menolak paket palsu maupun paket ulangan dari penyerang. Sementara itu empat bot bertemu lewat quick-match Elo seiring jendela pencariannya melebar.",
            "T: toggle attacker · L: toggle 5% loss · C: chat · R: replay the story",
            "T: nyalakan/matikan penyerang · L: loss 5% · C: chat · R: ulangi cerita",
            "OnlineDemo.cs", ["Master server", "Lobbies & chat", "Host migration", "Elo quick-match", "NAT punch-through", "Relay fallback", "AES-GCM encryption"],
            () => new OnlineDemo(), RunsInBrowser: false));
    }
}
