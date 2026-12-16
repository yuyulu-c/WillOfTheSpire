using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;
using static WillOfTheSpire.Rules.WillRun.Stop;

internal static partial class Checks
{
    private static void Inventory()
    {
        var run = new WillRun(null, new Random(54));
        var store = new WillRun.Stop(run, Visit.Merchant);
        DuelMessage frame = default;
        var channel = new LoopbackLink(9, message => frame = GameChecks.RoundTrip(message));
        channel.Exchange.OfferStop(run, store, null, 90);
        Assert(frame.Bottle == store.Bottle && frame.Draw!.SequenceEqual(run.Deck), "ordered permanent deck");
        var forge = new DuelMessage { Kind = DuelKind.Claim, Slot = Forge, Target = 2, Step = frame.Step };
        channel.Submit(forge with { Target = 255 });
        Assert(channel.Exchange.Take() is null && !store.Take(Forge, -1), "bad forge slot rejected");
        channel.Submit(forge);
        Assert(channel.Exchange.Take() is { } c && store.Take(c.Slot, c.Target) &&
            run.Gold == 39 && run.Deck[0] == Rage && run.Deck[2] == Rage.Plus(), "exact duplicate upgraded");
        Assert(!store.Take(Forge, 0) && store.Take(Potion) && run.Gold == 4 &&
            run.Potions.Single() == store.Bottle, "one paid service and flask");
        var rest = new WillRun.Stop(run, Visit.Rest);
        Assert(!rest.Take(Forge, 2) && rest.Take(Forge, 0) && !rest.Take(Potion) &&
            run.Deck[0].Upgraded() && run.Gold == 4, "free forge consumes rest action");
        for (int i = 1; i < 3; i++)
            Assert(new WillRun.Stop(run, Visit.Rest).Take(Potion), "brew in an empty slot");
        var full = new WillRun.Stop(run, Visit.Rest);
        Assert(!full.Take(Potion) && full.Take(0) && run.Potions.Count == 3, "no inventory overwrite");
        channel.Exchange.Sync(run);
        Assert(frame.Kind == DuelKind.Library && frame.Gold == 4 && frame.Draw!.SequenceEqual(run.Deck) &&
            frame.Belt!.SequenceEqual(run.Potions), "library snapshot");
        var combat = run.StartCombat();
        combat.Begin();
        channel.Exchange.Offer(combat, [new EnemyView("A", 30, 0, 0, 0, 0)], run);
        var drink = new DuelMessage { Kind = DuelKind.Drink, Step = frame.Step };
        channel.Submit(drink with { Slot = 3 });
        channel.Submit(drink with { Target = 1 });
        Assert(channel.Exchange.Take() is null && !run.Drink(0, false, out _) && run.Potions.Count == 3,
            "illegal target saves potion");
        channel.Submit(drink);
        channel.Submit(drink);
        Assert(channel.Exchange.Take() is { Kind: DuelKind.Drink } && channel.Exchange.Take() is null &&
            run.Drink(0, true, out var effect) && effect != default && run.Potions.Count == 2 &&
            combat.Energy == 3, "valid potion consumes one slot, no energy");
        channel.Exchange.OfferStop(run, new WillRun.Stop(run, Visit.Rest), null, 30);
        channel.Submit(drink with { Step = frame.Step });
        Assert(channel.Exchange.Take() is null, "potions only during combat");
        foreach (var id in Enum.GetValues<DrillCard>())
        {
            Assert(id.Plus().Base() == id && id.Plus().Plus() == id.Plus() &&
                TurnDeck.IsAttack(id) == TurnDeck.IsAttack(id.Plus()) &&
                TurnDeck.NeedsTarget(id) == TurnDeck.NeedsTarget(id.Plus()), "upgrade preserves identity");
            foreach (bool zh in new[] { false, true })
                Assert(WillCards.Text(id.Plus(), null, zh).Name.EndsWith('+'), "upgraded label");
        }
        var upgraded = new TurnDeck(new Random(9), null, [Legacy.Plus(), Rage.Plus(), Wall.Plus()], 0, 0);
        upgraded.Begin();
        Assert(!upgraded.TriggerLegacy(), "inactive legacy");
        Play(upgraded, Legacy.Plus());
        Assert(upgraded.Energy == 2 && upgraded.ActiveLegacies == 1 && upgraded.TriggerLegacy() &&
            !upgraded.TriggerLegacy(), "power latches before secondary death");
        Assert(Play(upgraded, Rage.Plus()).Strength == 2 && Play(upgraded, Wall.Plus()).Block == 14,
            "upgraded effects");
        upgraded.End();
        upgraded.Begin();
        Assert(upgraded.TriggerLegacy() && upgraded.Hand.Count == 2 && upgraded.Hand.All(c => c.Upgraded()),
            "power stays in play, upgraded cards reshuffle");
    }
}
