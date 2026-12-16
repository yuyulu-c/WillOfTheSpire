using System.Globalization;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

internal enum WillPile { Draw, Discard, Exhaust, Deck, Forge, Carry }
internal enum DeckOrder { Obtained, Type, Cost, Name }

// Keep the original slot even when two cards have the same ID. Only that slot
// is meaningful to the host when the player selects a card for forging.
internal readonly record struct PileEntry(int Slot, DrillCard Card)
{
    private static DrillCard[] Source(DuelMessage frame, WillPile pile) => (pile switch
    {
        WillPile.Draw => frame.Draw,
        WillPile.Discard => frame.Discard,
        WillPile.Exhaust => frame.Exhaust,
        WillPile.Deck when frame.Kind == DuelKind.Turn => frame.Deck,
        _ => frame.Draw
    }) ?? [];

    internal static bool Empty(DuelMessage frame, WillPile pile) => Source(frame, pile).Length == 0;

    internal static PileEntry[] List(DuelMessage frame, WillPile pile, DeckOrder order, bool descending,
        bool zh, bool preview = false)
    {
        var entries = Source(frame, pile).Select((card, i) => new PileEntry(i, card));
        if (pile == WillPile.Forge) entries = entries.Where(e => !e.Card.Upgraded());
        if (pile is not (WillPile.Deck or WillPile.Forge or WillPile.Carry)) return entries.ToArray();

        IEnumerable<PileEntry> Sort<T>(Func<PileEntry, T> key, IComparer<T>? comparer = null) =>
            descending ? entries.OrderByDescending(key, comparer) : entries.OrderBy(key, comparer);
        return (order switch
        {
            DeckOrder.Type => Sort(e => TurnDeck.IsAttack(e.Card) ? 0 : TurnDeck.IsSkill(e.Card) ? 1 : 2),
            DeckOrder.Cost => Sort(e => TurnDeck.Cost(preview ? e.Card.Plus() : e.Card)),
            DeckOrder.Name => Sort(e => WillCards.Text(e.Card.Base(), frame.Form, zh).Name,
                StringComparer.Create(CultureInfo.GetCultureInfo(zh ? "zh-CN" : "en-US"), true)),
            _ => Sort(e => e.Slot)
        }).ToArray();
    }
}
