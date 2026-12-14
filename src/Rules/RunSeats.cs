namespace WillOfTheSpire.Rules;

internal enum DrillMode { Direct, Loopback, Beast, Matriarch, Giant }

// Validate the final roster again after generation. Character selection order is not identity.
internal sealed record RunSeats(Roster Roster, bool IsWill, bool IsSoloDrill)
{
    public DrillMode Practice { get; init; }
    public bool UsesLoopback => IsSoloDrill && Practice != DrillMode.Direct;
    public Avatar? Form => Practice switch
    {
        DrillMode.Beast => Avatar.CeremonialBeast,
        DrillMode.Matriarch => Avatar.LagavulinMatriarch,
        DrillMode.Giant => Avatar.WaterfallGiant,
        _ => null
    };

    internal static RunSeats? Bind(ulong? winner, IReadOnlyList<Seat> seats,
        IEnumerable<ulong> generated, ulong local, bool solo)
    {
        if (winner is not ulong will || seats.Count is < 2 or > 4 ||
            seats.Any(s => !s.Compatible) || !seats.Any(s => s.Id == will) ||
            seats.Select(s => s.Id).Distinct().Count() != seats.Count) return null;

        var ids = generated.ToArray();
        if (!ids.Contains(local)) return null;
        if (solo)
        {
            // The two simulated seats have no relation to the real local player's network ID.
            if (seats.Count != 2 || ids.Length != 1) return null;
        }
        else if (ids.Length != seats.Count || !ids.ToHashSet().SetEquals(seats.Select(s => s.Id)))
            return null;

        var party = seats.Where(s => s.Id != will).Select(s => s.Id).ToArray();
        return new(new Roster(will, party), local == will && !solo, solo);
    }
}
