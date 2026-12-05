// Blitz.Net master server: rendezvous + relay + lobbies + quick-match on one UDP port.
// Made by Gravicode Studios, led by Kang Fadhil.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Blitz.Net.Networking;
using Blitz.Net.Online;

namespace Blitz.Net.MasterServer;

/// <summary>Settings from command-line arguments, falling back to environment variables, then defaults.</summary>
internal sealed record ServerSettings(
    int Port, IPAddress Bind, string Name, int MaxClients, int RelayKBps, double StatsInterval,
    string? IdentityFile, string? RatingsFile, bool Quiet)
{
    public static ServerSettings Parse(string[] args)
    {
        string? Get(string flag, string env)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            var e = Environment.GetEnvironmentVariable(env);
            return string.IsNullOrWhiteSpace(e) ? null : e;
        }
        int Int(string flag, string env, int def) => int.TryParse(Get(flag, env), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

        var bindText = Get("--bind", "BLITZ_MASTER_BIND");
        return new ServerSettings(
            Port: Int("--port", "BLITZ_MASTER_PORT", 27900),
            Bind: bindText is not null && IPAddress.TryParse(bindText, out var ip) ? ip : IPAddress.IPv6Any,
            Name: Get("--name", "BLITZ_MASTER_NAME") ?? "Blitz.Net Master",
            MaxClients: Int("--max-clients", "BLITZ_MASTER_MAX_CLIENTS", 1024),
            RelayKBps: Int("--relay-kbps", "BLITZ_MASTER_RELAY_KBPS", 256),
            StatsInterval: Int("--stats-interval", "BLITZ_MASTER_STATS_INTERVAL", 30),
            IdentityFile: Get("--identity", "BLITZ_MASTER_IDENTITY"),
            RatingsFile: Get("--ratings", "BLITZ_MASTER_RATINGS"),
            Quiet: args.Contains("--quiet") || Environment.GetEnvironmentVariable("BLITZ_MASTER_QUIET") == "1");
    }
}

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h")) { PrintHelp(); return 0; }
        if (args.Length >= 2 && args[0] == "gen-identity") return GenerateIdentity(args[1]);

        var settings = ServerSettings.Parse(args);
        void Log(string m) { if (!settings.Quiet || m.StartsWith('!')) Console.WriteLine($"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z] {m}"); }

        Log($"Blitz.Net master server - made by Gravicode Studios, led by Kang Fadhil");
        NetSecurity? security = null;
        if (settings.IdentityFile is { } idFile)
        {
            if (!File.Exists(idFile)) { Log($"! identity file not found: {idFile}"); return 2; }
            var key = NetSecurity.ImportIdentity(File.ReadAllBytes(idFile));
            security = new NetSecurity { ServerIdentity = key };
            Log($"lobby traffic encrypted; clients should pin {Convert.ToBase64String(NetSecurity.ExportPublicKey(key))}");
        }

        UdpTransport udp;
        try { udp = new UdpTransport(settings.Port, settings.Bind); }
        catch (Exception ex) { Log($"! cannot bind UDP {settings.Bind}:{settings.Port}: {ex.Message}"); return 1; }

        var options = new MasterServerOptions
        {
            Name = settings.Name,
            MaxClients = settings.MaxClients,
            RelayBytesPerSecond = settings.RelayKBps * 1024,
            Security = security,
        };
        using var master = new Online.MasterServer(udp, new UdpEndpointCodec(udp), options, Log);
        if (settings.RatingsFile is { } rf) LoadRatings(master, rf, Log);

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Cancel(); });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();

        Log($"listening on udp {udp.LocalEndPoint} as '{settings.Name}' (max {settings.MaxClients} clients, relay cap {settings.RelayKBps} KB/s per pair)");
        var clock = Stopwatch.StartNew();
        double nextStats = settings.StatsInterval;
        long lastRelayBytes = 0;
        while (!stop.IsCancellationRequested)
        {
            double now = clock.Elapsed.TotalSeconds;
            try { master.Update(now); }
            catch (Exception ex) { Log($"! update failed: {ex}"); } // one bad packet must never take the server down
            if (settings.StatsInterval > 0 && now >= nextStats)
            {
                var s = master.Stats;
                double kbps = (s.RelayedBytes - lastRelayBytes) / 1024.0 / settings.StatsInterval;
                lastRelayBytes = s.RelayedBytes;
                Log(string.Create(CultureInfo.InvariantCulture,
                    $"health: clients={s.Clients} lobbies={s.Lobbies} (open {s.OpenLobbies}) queue={s.QueuedTickets} relays={s.RelaySessions} relay={kbps:0.0}KB/s dropped={s.RelayDropped} matches={s.MatchesStarted} quick={s.QuickMatchesMade} msgs={s.MessagesReceived} mem={GC.GetTotalMemory(false) / 1048576.0:0.0}MB"));
                nextStats = now + settings.StatsInterval;
                if (settings.RatingsFile is { } file) SaveRatings(master, file, Log);
            }
            Thread.Sleep(2);
        }

        Log("shutting down: notifying clients");
        if (settings.RatingsFile is { } f) SaveRatings(master, f, Log);
        // Dispose sends (unacknowledged) disconnect notices to every client before the socket closes.
        master.Dispose();
        udp.Dispose();
        Log("bye");
        return 0;
    }

    private static int GenerateIdentity(string path)
    {
        using var key = NetSecurity.CreateIdentity();
        File.WriteAllBytes(path, key.ExportPkcs8PrivateKey());
        Console.WriteLine($"wrote {path}");
        Console.WriteLine($"public key (pin this in clients): {Convert.ToBase64String(NetSecurity.ExportPublicKey(key))}");
        return 0;
    }

    private static void LoadRatings(Online.MasterServer master, string path, Action<string> log)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.TryGetInt32(out int r)) master.SetRating(p.Name, r);
            log($"loaded {master.Ratings.Count} ratings from {path}");
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log($"! could not read ratings: {ex.Message}");
        }
    }

    private static void SaveRatings(Online.MasterServer master, string path, Action<string> log)
    {
        try
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                foreach (var (id, r) in master.Ratings) w.WriteNumber(id, r);
                w.WriteEndObject();
            }
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, ms.ToArray());
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException ex)
        {
            log($"! could not save ratings: {ex.Message}");
        }
    }

    private static void PrintHelp() => Console.WriteLine("""
        blitz-master - Blitz.Net rendezvous, relay, lobby and quick-match server
        Made by Gravicode Studios, led by Kang Fadhil.

        usage: blitz-master [options]
               blitz-master gen-identity <file>     create an ECDSA identity key and print its public key

        options (environment variable in brackets):
          --port <n>             UDP port, default 27900                 [BLITZ_MASTER_PORT]
          --bind <ip>            bind address, default all interfaces    [BLITZ_MASTER_BIND]
          --name <text>          server name shown to clients            [BLITZ_MASTER_NAME]
          --max-clients <n>      concurrent clients, default 1024        [BLITZ_MASTER_MAX_CLIENTS]
          --relay-kbps <n>       relay cap per peer pair, default 256    [BLITZ_MASTER_RELAY_KBPS]
          --stats-interval <s>   health log interval, 0 = off, def. 30   [BLITZ_MASTER_STATS_INTERVAL]
          --identity <file>      PKCS#8 key: encrypt + sign lobby traffic [BLITZ_MASTER_IDENTITY]
          --ratings <file>       JSON file to load/save Elo ratings      [BLITZ_MASTER_RATINGS]
          --quiet                only log errors                         [BLITZ_MASTER_QUIET=1]
        """);
}
