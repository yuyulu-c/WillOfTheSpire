using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

internal static partial class Checks
{
    private static void PileViews()
    {
        var run = new WillRun(null, new Random(81));
        var deck = run.StartCombat();
        deck.Begin();
        DuelMessage owner = default, spectator = default;
        var link = new TurnExchange(71, message => owner = GameChecks.RoundTrip(message));
        link.Observed += message => spectator = message;
        link.Offer(deck, [new EnemyView("Test", 10, 0, 0, 0, 0)], run);
        Assert(owner.Deck!.SequenceEqual(run.Deck) && !owner.Deck!.SequenceEqual(owner.Draw!),
            "battle carries the permanent deck separately from the remaining draw pile");
        Assert(spectator.Kind == DuelKind.Turn && spectator.Deck == null, "spectator does not get acquisition order");
        Assert(owner.Draw!.SequenceEqual(deck.DrawView().Order()), "private order stays out of browser");
        var frame = GameChecks.RoundTrip(owner with
        {
            Hand = [Sign, Rage], Playable = 3, Draw = [Wall, Wall.Plus()], Discard = [Horn, Dream, Horn],
            Exhaust = [Vent], Deck = [Rage, Legacy, Wall, Sign, Dream, Sign.Plus(), Rage]
        });
        DrillCard[] Ids(WillPile pile, DeckOrder sort = DeckOrder.Obtained, bool reverse = false, bool preview = false) =>
            PileEntry.List(frame, pile, sort, reverse, true, preview).Select(e => e.Card).ToArray();
        Assert(Ids(WillPile.Draw).SequenceEqual(frame.Draw!), "draw not substituted by deck");
        Assert(Ids(WillPile.Discard, DeckOrder.Cost, true).SequenceEqual(frame.Discard!), "discard not reordered");
        Assert(Ids(WillPile.Exhaust).SequenceEqual(frame.Exhaust!), "exhaust includes the exhausted card");
        Assert(Ids(WillPile.Deck).SequenceEqual(frame.Deck!), "permanent order unaffected by combat");
        Assert(Ids(WillPile.Deck, DeckOrder.Obtained, true).SequenceEqual(frame.Deck!.Reverse()), "reverse acquisition");
        Assert(Ids(WillPile.Deck, DeckOrder.Type).SequenceEqual(new[] { Rage, Rage, Wall, Sign, Dream, Sign.Plus(), Legacy }),
            "attack skill power order is stable across duplicate cards");
        Assert(Ids(WillPile.Deck, DeckOrder.Cost).SequenceEqual(new[] { Dream, Rage, Wall, Sign.Plus(), Rage, Legacy, Sign }),
            "upgraded costs sort separately from template costs");
        Assert(Ids(WillPile.Deck, DeckOrder.Cost, true, true).SequenceEqual(new[] { Rage, Legacy, Wall, Sign, Sign.Plus(), Rage, Dream }),
            "preview sorts by displayed costs without mutating the deck");
        var names = frame with { Deck = [Wall, Dream, Rage, Rage.Plus()] };
        foreach (bool zh in new[] { false, true })
        {
            var sorted = PileEntry.List(names, WillPile.Deck, DeckOrder.Name, false, zh);
            Assert(sorted.Select(e => e.Card).SequenceEqual(zh ? new[] { Rage, Rage.Plus(), Wall, Dream }
                : new[] { Dream, Rage, Rage.Plus(), Wall }), "localized name sort and stable ties");
        }
        var book = GameChecks.RoundTrip(DuelMessage.Book(run));
        Assert(PileEntry.List(book, WillPile.Deck, DeckOrder.Obtained, false, false).Select(e => e.Card)
            .SequenceEqual(run.Deck), "map and battle show the same inventory");
        var max = GameChecks.RoundTrip(owner with
        {
            Deck = Enumerable.Range(0, 255).Select(i => i % 2 == 0 ? Wall : Dream.Plus()).ToArray(),
            Draw = [], Exhaust = [], Discard = []
        });
        foreach (var order in Enum.GetValues<DeckOrder>())
        foreach (bool reverse in new[] { false, true })
        {
            var displayed = PileEntry.List(max, WillPile.Deck, order, reverse, true);
            Assert(displayed.Length == 255 && displayed.OrderBy(e => e.Slot).Select(e => e.Card)
                .SequenceEqual(max.Deck!), "all 255 slots round-trip independent of sort");
            foreach (var pile in new[] { WillPile.Draw, WillPile.Discard, WillPile.Exhaust })
                Assert(PileEntry.Empty(max, pile) && PileEntry.List(max, pile, order, reverse, true).Length == 0,
                    "empty pile stays empty");
        }
        foreach (var bad in new[] { new DrillCard[256], new[] { (DrillCard)127 } })
        {
            try { GameChecks.RoundTrip(owner with { Deck = bad }); }
            catch (InvalidDataException) { Assert(true, "malformed deck rejected"); continue; }
            throw new Exception("Accepted invalid deck snapshot");
        }
    }

    private static void SortedForge()
    {
        foreach (var order in Enum.GetValues<DeckOrder>())
        foreach (bool reverse in new[] { false, true })
        foreach (bool preview in new[] { false, true })
        {
            var run = new WillRun(null, new Random(8));
            Assert(new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Forge, 0), "prepare duplicate test");
            var before = run.Deck.ToArray();
            DuelMessage offer = default;
            var link = new LoopbackLink(9, f => offer = GameChecks.RoundTrip(f));
            var shop = new WillRun.Stop(run, Visit.Merchant);
            link.Exchange.OfferStop(run, shop, null, 90);
            var cards = PileEntry.List(offer, WillPile.Forge, order, reverse, true, preview);
            Assert(cards.Length == before.Length - 1 && cards.All(e => !e.Card.Upgraded() && e.Slot != 0),
                "forge hides previously upgraded copies");
            var pick = cards.Where(e => e.Card == Rage).ElementAt(1);
            var command = new DuelMessage
            {
                Kind = DuelKind.Claim, Step = offer.Step, Slot = WillRun.Stop.Forge, Target = (byte)pick.Slot
            };
            link.Submit(command);
            link.Submit(command);
            Assert(link.Exchange.Take() is { } answer && shop.Take(answer.Slot, answer.Target) &&
                link.Exchange.Take() == null, "sorted selection committed exactly once");
            before[pick.Slot] = Rage.Plus();
            Assert(run.Deck.SequenceEqual(before) && run.Gold == 39 && !offer.Draw![pick.Slot].Upgraded(),
                "only the selected original slot changed; offer snapshot stays immutable");
        }
    }
}
