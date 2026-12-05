namespace Blitz.Net.Online;

/// <summary>Classic Elo rating (kept simple on purpose: one number per player, no uncertainty term).</summary>
public static class EloRating
{
    /// <summary>Rating new players start with.</summary>
    public const int Default = 1500;

    /// <summary>Probability that A beats B.</summary>
    public static double Expected(double ratingA, double ratingB) => 1.0 / (1.0 + Math.Pow(10, (ratingB - ratingA) / 400.0));

    /// <summary>Returns updated ratings. <paramref name="scoreA"/> is 1 for a win, 0.5 for a draw, 0 for a loss.</summary>
    public static (int A, int B) Update(int ratingA, int ratingB, double scoreA, double k = 32)
    {
        double ea = Expected(ratingA, ratingB);
        double delta = k * (scoreA - ea);
        return ((int)Math.Round(ratingA + delta), (int)Math.Round(ratingB - delta));
    }
}

/// <summary>Search-window tuning for <see cref="Matchmaker"/>.</summary>
public sealed class MatchmakerOptions
{
    /// <summary>Allowed rating difference when a ticket enters the queue.</summary>
    public int InitialWindow { get; init; } = 50;
    /// <summary>Window growth per second waited (so nobody waits forever).</summary>
    public double WidenPerSecond { get; init; } = 25;
    /// <summary>Upper bound of the window.</summary>
    public int MaxWindow { get; init; } = 800;
    /// <summary>After this long, a ticket also accepts players from any region.</summary>
    public double RegionRelaxSeconds { get; init; } = 20;
}

/// <summary>A player waiting for a quick-match.</summary>
public sealed class MatchTicket
{
    public MatchTicket(uint sessionId, int rating, string gameMode, string region, int playersPerMatch, double enqueuedAt)
    {
        SessionId = sessionId; Rating = rating; GameMode = gameMode; Region = region;
        PlayersPerMatch = Math.Clamp(playersPerMatch, 2, OnlineProtocol.MaxPlayers); EnqueuedAt = enqueuedAt;
    }

    public uint SessionId { get; }
    public int Rating { get; }
    public string GameMode { get; }
    public string Region { get; }
    public int PlayersPerMatch { get; }
    public double EnqueuedAt { get; }
}

/// <summary>
/// Rating-based quick-match queue. Each ticket's acceptable rating difference starts at
/// <see cref="MatchmakerOptions.InitialWindow"/> and widens with waiting time; two players are compatible when their
/// difference fits inside <em>both</em> of their windows (so a newcomer is not thrown at a veteran just because the
/// veteran has waited long). Groups are formed oldest-ticket-first, picking the closest compatible ratings.
/// </summary>
public sealed class Matchmaker
{
    private readonly List<MatchTicket> _tickets = [];
    private readonly List<MatchTicket> _candidates = [];

    public Matchmaker(MatchmakerOptions? options = null) => Options = options ?? new MatchmakerOptions();

    public MatchmakerOptions Options { get; }

    /// <summary>Waiting tickets, oldest first.</summary>
    public IReadOnlyList<MatchTicket> Tickets => _tickets;

    /// <summary>Current window of a ticket.</summary>
    public int Window(MatchTicket t, double now)
        => (int)Math.Min(Options.MaxWindow, Options.InitialWindow + Options.WidenPerSecond * Math.Max(0, now - t.EnqueuedAt));

    public void Add(MatchTicket ticket)
    {
        Remove(ticket.SessionId);
        _tickets.Add(ticket);
    }

    public bool Remove(uint sessionId) => _tickets.RemoveAll(t => t.SessionId == sessionId) > 0;

    public bool Contains(uint sessionId) => _tickets.Exists(t => t.SessionId == sessionId);

    /// <summary>Forms as many groups as possible and removes their tickets from the queue.</summary>
    public List<List<MatchTicket>> FormMatches(double now)
    {
        var result = new List<List<MatchTicket>>();
        for (int i = 0; i < _tickets.Count; i++)
        {
            var anchor = _tickets[i];
            _candidates.Clear();
            foreach (var t in _tickets)
                if (t != anchor && Compatible(anchor, t, now)) _candidates.Add(t);
            if (_candidates.Count < anchor.PlayersPerMatch - 1) continue;
            _candidates.Sort((a, b) => Math.Abs(a.Rating - anchor.Rating).CompareTo(Math.Abs(b.Rating - anchor.Rating)));
            var group = new List<MatchTicket> { anchor };
            foreach (var c in _candidates)
            {
                if (group.Count == anchor.PlayersPerMatch) break;
                // every member must be compatible with every other member
                if (group.TrueForAll(g => g == anchor || Compatible(g, c, now))) group.Add(c);
            }
            if (group.Count < anchor.PlayersPerMatch) continue;
            foreach (var g in group) _tickets.Remove(g);
            result.Add(group);
            i = -1; // restart: the list changed
        }
        return result;
    }

    private bool Compatible(MatchTicket a, MatchTicket b, double now)
    {
        if (a.PlayersPerMatch != b.PlayersPerMatch) return false;
        if (!string.Equals(a.GameMode, b.GameMode, StringComparison.OrdinalIgnoreCase)) return false;
        bool relaxed = now - a.EnqueuedAt >= Options.RegionRelaxSeconds && now - b.EnqueuedAt >= Options.RegionRelaxSeconds;
        if (!relaxed && a.Region.Length > 0 && b.Region.Length > 0 && !string.Equals(a.Region, b.Region, StringComparison.OrdinalIgnoreCase)) return false;
        int diff = Math.Abs(a.Rating - b.Rating);
        return diff <= Window(a, now) && diff <= Window(b, now);
    }
}
