namespace QuantDesk.Modules.Arena.Application;

public sealed record ArenaContactSnapshot(string Status, DateTimeOffset? LastContactUtc,
    DateTimeOffset? GraceEndsAtUtc, DateTimeOffset? ReconnectedAtUtc);

/// <summary>Process-local, advisory contact tracking. Only authenticated match reads
/// may call Observe. Reports contact evidence; the trusted market runner alone persists automatic adjudication.</summary>
public sealed class ArenaContactTracker
{
    public static readonly TimeSpan ContactTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan ReconnectWindow = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ReconnectedNotice = TimeSpan.FromSeconds(10);
    private readonly object gate = new();
    private readonly Dictionary<Guid, Contact[]> matches = new();
    private sealed class Contact
    {
        public DateTimeOffset? Last;
        public DateTimeOffset? Reconnected;
    }

    public ArenaContactSnapshot Observe(Guid matchId, int slot, DateTimeOffset now)
    {
        if (matchId == Guid.Empty || slot is not (1 or 2) || now.Offset != TimeSpan.Zero)
            throw new ArgumentException("Canonical match, slot and UTC required.");
        lock (gate)
        {
            if (!matches.TryGetValue(matchId, out var pair))
                matches.Add(matchId, pair = [new Contact(), new Contact()]);
            // If both contacts expired, the first returning browser is not proof that
            // its opponent abandoned. Re-establish evidence after a shared outage.
            if (pair.All(c => c.Last is DateTimeOffset last && now - last >= ContactTimeout + ReconnectWindow))
                foreach (var contact in pair) { contact.Last = null; contact.Reconnected = null; }
            var self = pair[slot - 1];
            var other = pair[2 - slot];
            // Concurrent delayed requests cannot move a timestamp backwards.
            if (self.Last is not DateTimeOffset previous || now >= previous)
            {
                if (self.Last is DateTimeOffset old && now - old >= ContactTimeout)
                    self.Reconnected = now;
                self.Last = now;
            }
            if (other.Last is not DateTimeOffset last)
                return new("Unknown", null, null, null);
            var age = now - last;
            if (age < ContactTimeout)
            {
                var recentlyReturned = other.Reconnected is DateTimeOffset returned && now >= returned && now - returned < ReconnectedNotice;
                return new(recentlyReturned ? "Reconnected" : "Recent", last, null, other.Reconnected);
            }
            var grace = last + ContactTimeout + ReconnectWindow;
            return new(now < grace ? "Interrupted" : "Absent", last, grace, other.Reconnected);
        }
    }

    // Both participants must have been seen during this running match. A fresh process,
    // two absent players or a clock regression are not evidence of abandonment.
    public int? AbandonedSlot(Guid matchId, DateTimeOffset started, DateTimeOffset now)
    {
        lock (gate)
        {
            if (!matches.TryGetValue(matchId,out var pair) || pair[0].Last is not DateTimeOffset first || pair[1].Last is not DateTimeOffset second ||
                first < started || second < started || first > now || second > now) return null;
            var a=now-first;var b=now-second;
            if(a>=ContactTimeout+ReconnectWindow && b<ContactTimeout)return 1;
            if(b>=ContactTimeout+ReconnectWindow && a<ContactTimeout)return 2;
            return null;
        }
    }

    public void Prune(DateTimeOffset now)
    {
        lock (gate)
        {
            // Preserve absent opponents while either player still contacts this match.
            foreach (var id in matches.Where(x => x.Value.All(c => c.Last is not DateTimeOffset last || now - last > TimeSpan.FromMinutes(10)))
                .Select(x => x.Key).ToArray()) matches.Remove(id);
        }
    }
}
