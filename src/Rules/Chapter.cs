namespace WillOfTheSpire.Rules;

public enum Region { Overgrowth, Underdocks, Hive, Glory }
public enum Avatar
{
    CeremonialBeast, TheKin, Vantom, LagavulinMatriarch, SoulFysh, WaterfallGiant,
    KnowledgeDemon, TheInsatiable, KaiserCrab, Queen, TestSubject, Aeonglass
}
public enum CardKind { Curse, Blessing, Signature, Common }
public sealed record Card(CardKind Kind, Avatar? Origin, string Key, bool Upgraded = false);

public static class Chapter
{
    private static Avatar[] Pool(Region region) => region switch
        {
            Region.Overgrowth => [Avatar.CeremonialBeast, Avatar.TheKin, Avatar.Vantom],
            Region.Underdocks => [Avatar.LagavulinMatriarch, Avatar.SoulFysh, Avatar.WaterfallGiant],
            Region.Hive => [Avatar.KnowledgeDemon, Avatar.TheInsatiable, Avatar.KaiserCrab],
            Region.Glory => [Avatar.Queen, Avatar.TestSubject, Avatar.Aeonglass],
            _ => throw new ArgumentOutOfRangeException(nameof(region))
        };

    public static IReadOnlyList<Avatar> Candidates(Region region, params Avatar[] bosses)
    {
        var pool = Pool(region);
        if ((bosses.Length != 1 && !(region == Region.Glory && bosses.Length == 2)) ||
            bosses.Distinct().Count() != bosses.Length || bosses.Except(pool).Any())
            throw new ArgumentException("Invalid act boss selection.");
        return pool.Except(bosses).ToArray();
    }

    // Indices refer to a frozen, permanent deck, not the current combat piles.
    public static IReadOnlyList<Card> BuildDeck(Region region, Avatar avatar,
        IReadOnlyList<Card> previous, params int[] selected)
    {
        if (!Pool(region).Contains(avatar))
            throw new ArgumentException("Avatar is not in this region.");
        var (attacks, skills, limit) = region switch
        {
            Region.Overgrowth or Region.Underdocks => (5, 5, 0),
            Region.Hive => (4, 4, 5),
            Region.Glory => (3, 4, 8),
            _ => throw new ArgumentOutOfRangeException(nameof(region))
        };
        if (selected.Length > limit || selected.Distinct().Count() != selected.Length ||
            selected.Any(i => i < 0 || i >= previous.Count))
            throw new ArgumentException("Invalid carry selection.");

        var cards = new List<Card>();
        for (int i = 0; i < attacks; i++) cards.Add(new(CardKind.Curse, avatar, "curse"));
        for (int i = 0; i < skills; i++) cards.Add(new(CardKind.Blessing, avatar, "blessing"));
        cards.Add(new(CardKind.Signature, avatar, "signature"));
        foreach (int index in selected)
        {
            var card = previous[index];
            cards.Add(card.Kind is CardKind.Curse or CardKind.Blessing
                ? card with { Origin = avatar } : card);
        }
        return cards;
    }
}
