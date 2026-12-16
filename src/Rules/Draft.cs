namespace WillOfTheSpire.Rules;

public enum DraftMode : byte { Off, Random, Volunteer }
public readonly record struct Seat(ulong Id, bool Compatible = false, bool Volunteer = false);

public sealed record Roster(ulong Will, IReadOnlyList<ulong> Climbers)
{
    public int HealthPercent => Scale(Climbers.Count);
    internal static int Scale(int climberCount) => 100 + 75 * (climberCount - 1);
    public bool AllowCoopRewards => Climbers.Count > 1;
}

// Only the host mutates the draft. Clients render the host's seat order, never their own draw.
internal sealed class Draft(ulong host)
{
    public DraftMode Mode { get; private set; }
    public uint Revision { get; private set; }
    public IReadOnlyList<Seat> Seats { get; private set; } = [];
    public Roster? Result { get; private set; }
    internal void RestartConsent() => Revision++;

    public bool CanDraw => Mode != DraftMode.Off && Result is null &&
        Seats.Count is >= 2 and <= 4 && Seats.All(s => s.Compatible);

    public void Reset(DraftMode mode, IEnumerable<ulong> members)
    {
        var ids = members.ToArray();
        if (!Enum.IsDefined(mode) || ids.Length is < 1 or > 4 ||
            ids.Distinct().Count() != ids.Length || !ids.Contains(host))
            throw new ArgumentException("Invalid draft or lobby.");
        Revision++;
        Mode = mode;
        Result = null;
        Seats = ids.Select(id => new Seat(id, id == host)).ToArray();
    }

    public bool Receive(ulong sender, uint revision, bool compatible, bool volunteer)
    {
        if (revision != Revision || Mode == DraftMode.Off || Result != null)
            return false;
        var update = new Seat(sender, compatible, compatible && Mode == DraftMode.Volunteer && volunteer);
        if (!Seats.Any(s => s.Id == sender && s != update))
            return false;
        Seats = Seats.Select(s => s.Id == sender ? update : s).ToArray();
        return true;
    }

    public Roster Draw(Random random)
    {
        if (!CanDraw) throw new InvalidOperationException("Draft not ready.");
        var pool = Seats.Where(s => s.Volunteer).ToArray();
        if (pool.Length == 0) pool = Seats.ToArray();
        var will = pool[random.Next(pool.Length)].Id;
        var climbers = Seats.Where(s => s.Id != will).Select(s => s.Id).ToArray();
        Revision++;
        return Result = new Roster(will, climbers);
    }
}
