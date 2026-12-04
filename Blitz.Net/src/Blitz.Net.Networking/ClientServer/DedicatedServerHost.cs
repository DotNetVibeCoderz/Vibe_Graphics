using System.Diagnostics;

namespace Blitz.Net.Networking;

/// <summary>Per-tick information passed to server logic.</summary>
public readonly record struct ServerTick(long Index, double Time, double DeltaTime);

/// <summary>
/// Headless fixed-rate server loop: pumps a <see cref="NetServer"/>, invokes game logic at <see cref="TickRate"/> Hz and
/// sleeps between ticks. Suitable for a console "dedicated server" process:
/// <code>
/// using var host = new DedicatedServerHost(new NetServer(new UdpTransport(7777)), tickRate: 30);
/// host.Tick += t => world.Step(t.DeltaTime);
/// host.RunConsole(); // Ctrl+C to stop
/// </code>
/// </summary>
public sealed class DedicatedServerHost : IDisposable
{
    private readonly Action<string> _log;

    public DedicatedServerHost(NetServer server, int tickRate = 30, Action<string>? log = null)
    {
        Server = server ?? throw new ArgumentNullException(nameof(server));
        if (tickRate is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(tickRate));
        TickRate = tickRate;
        _log = log ?? (m => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {m}"));
        Server.ClientConnected += c => _log($"client {c.Id} connected ({Server.Connections.Count}/{Server.Config.MaxClients})");
        Server.ClientDisconnected += (c, r) => _log($"client {c.Id} disconnected: {r}");
    }

    /// <summary>The network server.</summary>
    public NetServer Server { get; }

    /// <summary>Simulation ticks per second.</summary>
    public int TickRate { get; }

    /// <summary>Ticks executed.</summary>
    public long TickCount { get; private set; }

    /// <summary>Game logic, called once per tick after network receive and before network send.</summary>
    public event Action<ServerTick>? Tick;

    /// <summary>
    /// Advances the host to <paramref name="now"/>: runs as many fixed ticks as are due (capped to avoid a spiral of
    /// death after a stall). Useful for tests or embedding in another loop.
    /// </summary>
    public void Step(double now)
    {
        double dt = 1.0 / TickRate;
        int maxCatchUp = 5;
        if (double.IsNaN(_nextTick)) _nextTick = now;
        Server.Update(now); // receive (and deliver) everything that arrived
        while (now >= _nextTick && maxCatchUp-- > 0)
        {
            Tick?.Invoke(new ServerTick(TickCount++, _nextTick, dt));
            _nextTick += dt;
        }
        if (now - _nextTick > dt * 5) _nextTick = now; // fell far behind: resync instead of bursting
        Server.Update(now); // flush anything queued by the tick handler
    }

    private double _nextTick = double.NaN;

    /// <summary>Runs until <paramref name="cancellation"/> is cancelled.</summary>
    public void Run(CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew();
        _log($"server running at {TickRate} Hz");
        while (!cancellation.IsCancellationRequested)
        {
            double now = clock.Elapsed.TotalSeconds;
            Step(now);
            double sleep = _nextTick - clock.Elapsed.TotalSeconds;
            if (sleep > 0.002) Thread.Sleep(TimeSpan.FromSeconds(sleep - 0.001));
            else Thread.Yield();
        }
        _log("server stopping");
    }

    /// <summary>Runs on the console until Ctrl+C.</summary>
    public void RunConsole()
    {
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += handler;
        try { Run(cts.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    public void Dispose()
    {
        foreach (var c in Server.Connections.ToArray()) Server.Disconnect(c);
        Server.Dispose();
    }
}
