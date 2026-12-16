using MegaCrit.Sts2.Core.Entities.Players;

namespace WillOfTheSpire.Rules;

internal enum DrillMode { Direct, Loopback, Beast, Matriarch, Giant, Expedition, AgainstWill }
internal enum CheckpointMode : byte { Off, New, Resume }

// Validate the final roster again after generation. Character selection order is not identity.
internal sealed record RunSeats(Roster Roster, bool IsWill, bool IsSoloDrill)
{
    public DrillMode Practice { get; init; }
    public CheckpointMode Checkpoint { get; init; }
    public bool Chapters => Practice is DrillMode.Expedition or DrillMode.AgainstWill;
    public bool Automatic => IsSoloDrill && Practice == DrillMode.AgainstWill;
    public bool UsesLoopback => IsSoloDrill && Practice != DrillMode.Direct;

    // Preserve the host's seat order across differently ordered local player lists.
    // Never mutate the real run/lobby when computing the climber-only projection.
    internal Player[]? ProjectClimbers(IReadOnlyList<Player> players, IEnumerable<ulong> lobby)
    {
        if (IsSoloDrill || Roster.Climbers.Count is < 1 or > 3 ||
            players.Count != Roster.Climbers.Count + 1) return null;
        var members = lobby.ToArray();
        var expected = Roster.Climbers.Append(Roster.Will).ToHashSet();
        if (members.Length != players.Count || expected.Count != players.Count ||
            !expected.SetEquals(members) || !expected.SetEquals(players.Select(p => p.NetId))) return null;
        var byId = players.ToDictionary(p => p.NetId);
        return Roster.Climbers.Select(id => byId[id]).ToArray();
    }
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
