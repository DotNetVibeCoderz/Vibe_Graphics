using System.Buffers.Binary;
using Blitz.Net.Networking;

// A headless dedicated server. Clients send their position (two floats) unreliably; every tick the
// server broadcasts a snapshot of all players. Replace the protocol with your game's messages.
//
//   dotnet run -- --port 7777 --tick 30 --max 16

int port = Arg("--port", 7777);
int tickRate = Arg("--tick", 30);
int maxClients = Arg("--max", 16);

var players = new Dictionary<NetConnection, (float X, float Y)>();
var server = new NetServer(new UdpTransport(port), new NetConfig { MaxClients = maxClients });

server.ClientConnected += c => { players[c] = (0, 0); Console.WriteLine($"+ {c.Address} joined ({players.Count}/{maxClients})"); };
server.ClientDisconnected += (c, why) => { players.Remove(c); Console.WriteLine($"- {c.Address} left: {why}"); };
server.MessageReceived += (c, msg, _) =>
{
    if (msg.Length < 8) return; // ignore malformed input instead of trusting the client
    players[c] = (BinaryPrimitives.ReadSingleLittleEndian(msg), BinaryPrimitives.ReadSingleLittleEndian(msg[4..]));
};

var snapshot = new byte[1 + maxClients * 8];
using var host = new DedicatedServerHost(server, tickRate, Console.WriteLine);
host.Tick += _ =>
{
    // Snapshot: [count][x y]*  sent unreliably; a lost one is replaced by the next tick's.
    int n = 0;
    foreach (var (x, y) in players.Values)
    {
        BinaryPrimitives.WriteSingleLittleEndian(snapshot.AsSpan(1 + n * 8), x);
        BinaryPrimitives.WriteSingleLittleEndian(snapshot.AsSpan(5 + n * 8), y);
        n++;
    }
    snapshot[0] = (byte)n;
    if (n > 0) server.Broadcast(snapshot.AsSpan(0, 1 + n * 8));
};

Console.WriteLine($"BlitzGame server on UDP port {port}, {tickRate} ticks/s, up to {maxClients} players. Ctrl+C to stop.");
host.RunConsole();
return 0;

int Arg(string name, int fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int v) ? v : fallback;
}
