using MegaCrit.Sts2.Core.Rooms;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

internal static partial class Checks
{
    private static void Progression()
    {
        var run = new WillRun(Avatar.LagavulinMatriarch, new Random(77));
        var other = new WillRun(null, new Random(0));
        Assert(run.Deck.Count == 11 && run.Gold == 99 && run.Relics.Count == 0, "starting inventory");
        var first = run.Victory(RoomType.Monster);
        Assert(first.Gold == 15 && first.Relic is null && first.Choices.Distinct().Count() == 3, "normal offer");
        Assert(!run.Finish(first, -1) && !run.Finish(first, 3), "reject invalid claims");
        Assert(run.Finish(first, 1) && run.Deck[^1] == first.Choices[1] && !run.Finish(first, 2), "one permanent pick");
        var deck = run.StartCombat();
        deck.Begin();
        Assert(deck.DrawCount + deck.Hand.Count == 12, "reward joins subsequent battle");
        var skip = run.Victory(RoomType.Event);
        Assert(run.Finish(skip, null) && !run.Finish(skip, 0) && run.Deck.Count == 12, "timeout skips once");
        int gold = run.Gold;
        for (int i = 0; i < 3; ++i)
        {
            var elite = run.Victory(RoomType.Elite);
            Assert(elite.Gold == 0 && run.Gold == gold && elite.Relic.HasValue && run.Relics.Count == i + 1,
                "elite cannot pay gold");
            Assert(!run.Finish(skip, 1) && run.Finish(elite, null), "relic independent of card skip");
        }
        Assert(run.Relics.Distinct().Count() == 3, "relic bag");
        var next = run.StartCombat();
        next.Begin();
        Assert(next.Hand.Count == 6 && next.Energy == 4, "first round relics");
        next.End();
        next.Begin();
        Assert(next.Energy == 4 && next.Hand.Count == 5, "hourglass");
        next.End();
        next.Begin();
        Assert(next.Energy == 3 && next.Shuffled, "no bonus leakage");
        var boss = run.Victory(RoomType.Boss);
        Assert(boss.Gold == 40 && run.Gold == gold + 40 && run.Finish(boss, 0), "boss funds");
        Assert(other.Gold == 99 && other.Relics.Count == 0 && other.Deck.Count == 11, "new run isolation");
        var starter = other.StartCombat();
        for (int i = 0; i < 3; ++i)
        {
            starter.Begin();
            int slot = starter.Hand.ToList().IndexOf(Prepare);
            if (slot >= 0) starter.TryPlay(slot, false, out _);
            starter.End();
        }
        Assert(starter.ExhaustView().SequenceEqual([Prepare]) && other.StartCombat().DiscardView().Contains(Prepare),
            "combat exhaust is not permanent");
    }

    private static void RewardWire()
    {
        var run = new WillRun(Avatar.WaterfallGiant, new Random(7));
        DuelMessage frame = default;
        var exchange = new TurnExchange(8, message => frame = GameChecks.RoundTrip(message));
        var prize = run.Victory(RoomType.Elite);
        exchange.OfferReward(run, prize, Avatar.WaterfallGiant);
        Assert(frame is { Kind: DuelKind.Reward, Gold: 99, Gain: 0, Seconds: 30, Hand.Length: 3, Draw.Length: 11 }
            && frame.Relic == prize.Relic && frame.Hand.SequenceEqual(prize.Choices), "reward wire");
        var cmd = GameChecks.RoundTrip(new DuelMessage { Kind = DuelKind.Claim, Step = frame.Step, Slot = 2 });
        Assert(!exchange.Receive(cmd, 7) && !exchange.Receive(cmd with { Slot = 3 }, 8) &&
            !exchange.Receive(cmd with { Kind = DuelKind.Play }, 8), "claim phase isolation");
        Assert(exchange.Receive(cmd, 8) && !exchange.Receive(cmd, 8) &&
            exchange.Take() is { Kind: DuelKind.Claim, Slot: 2 }, "claim command");
        run.Finish(prize, cmd.Slot);
        exchange.End();
        Assert(!exchange.Receive(cmd, 8), "late claim");
        var deck = run.StartCombat();
        deck.Begin();
        exchange.Offer(deck, [new EnemyView("test", 44, 1, 1, 0, 0)]);
        Assert(!exchange.Receive(cmd with { Step = frame.Step }, 8), "claim is not a play");
        var play = new DuelMessage { Kind = DuelKind.Play, Slot = 1, Step = frame.Step };
        Assert(exchange.Receive(play, 8) && exchange.Take() is { Kind: DuelKind.Play }, "play received");
        exchange.Resolved(play);
        Assert(frame is { Kind: DuelKind.Resolved, Slot: 1 } && frame.Step > play.Step &&
            !exchange.Receive(play, 8), "animation after authority, no duplicate play");
    }

    private static void Stops()
    {
        // This case buys two ordinary skills out of 99 gold, independent of pool order.
        var (run, shop) = Enumerable.Range(0, 200)
            .Select(seed => new WillRun(null, new Random(seed)))
            .Select(r => (r, new WillRun.Stop(r, Visit.Merchant)))
            .First(pair => pair.Item2.Choices.Skip(2).All(c => WillRun.Stop.Price(c) == 45));
        Assert(shop.Choices.Distinct().Count() == 4 && shop.Choices.Count(TurnDeck.IsAttack) == 2 &&
            shop.Stock.HasValue && shop.Limit == 90, "merchant stock");
        Assert(!shop.Take(-1) && !shop.Take(4) && !shop.Take(8) && run.Gold == 99,
            "reject missing or unaffordable slot");
        DuelMessage view = default;
        var link = new LoopbackLink(3, msg => view = GameChecks.RoundTrip(msg));
        link.Exchange.OfferStop(run, shop, null, 90);
        Assert(view is { Visit: Visit.Merchant, Seconds: 90, Gold: 99, Hand.Length: 4 } &&
            view.Relic == shop.Stock && view.Playable == 239, "stock across link");
        var purchase = new DuelMessage { Kind = DuelKind.Claim, Slot = 2, Step = view.Step };
        link.Submit(purchase with { Slot = 4 });
        Assert(!link.Exchange.Take().HasValue, "unaffordable relic blocked");
        link.Submit(purchase);
        Assert(link.Exchange.Take() is { } bought && shop.Take(bought.Slot) && !shop.Take(2) &&
            run.Deck[^1] == shop.Choices[2] && run.Gold == 54, "pay once");
        link.Exchange.OfferStop(run, shop, null, 37);
        link.Submit(purchase);
        link.Submit(purchase with { Step = view.Step });
        Assert(!link.Exchange.Take().HasValue && view is { Gold: 54, Seconds: 37, Sold: 4 },
            "no rebuy or timer reset");
        Assert(shop.Take(3) && run.Gold == 9 && shop.Available == 0 && shop.Take(null) &&
            run.Deck.Count == 13 && shop.Done, "timeout retains purchases");
        var camp = new WillRun.Stop(run, Visit.Rest);
        link.Exchange.OfferStop(run, camp, null, 45);
        Assert(view is { Visit: Visit.Rest, Seconds: 45, Hand.Length: 2, Playable: 103 }, "plan offers two cards");
        Assert(camp.Take(2) && !camp.Take(0) && run.Deck.Count == 13, "prepare instead of plan");
        var battle = run.StartCombat();
        battle.Begin();
        Assert(battle.Energy == 4, "prepare first turn");
        battle.End();
        battle.Begin();
        Assert(battle.Energy == 3, "one round");
        var another = run.StartCombat();
        another.Begin();
        Assert(another.Energy == 3, "one fight");
        var plan = new WillRun.Stop(run, Visit.Rest);
        Assert(plan.Take(0) && !plan.Take(1) && run.Deck[^1] == plan.Choices[0] && run.Gold == 9,
            "plan one card without buying");
        var abandoned = new WillRun.Stop(run, Visit.Rest);
        Assert(abandoned.Take(null) && !abandoned.Take(0) && run.Deck.Count == 14, "camp timeout");
        for (int i = 0; i < 3; ++i) run.Finish(run.Victory(RoomType.Boss), null);
        var rich = new WillRun.Stop(run, Visit.Merchant);
        Assert(rich.Take(4) && !rich.Take(4) && run.Relics.Single() == rich.Stock && run.Gold == 9,
            "merchant relic enters the run exactly once");
    }

    private static void GrowthCards()
    {
        var payment = new TurnDeck(new Random(3), Avatar.LagavulinMatriarch,
            [Dream, Curl, Cornered, Awaken, Rage], 0, 0);
        payment.Begin();
        var initial = payment.Hand.ToList();
        int dream = initial.IndexOf(Dream), paid = initial.IndexOf(Cornered);
        Assert(!payment.TryResolve(dream, false, out _, out _, payment: initial.IndexOf(Curl)) &&
            payment.Hand.SequenceEqual(initial) && payment.ExhaustCount == 0, "illegal burn changes nothing");
        DuelMessage frame = default;
        var link = new LoopbackLink(7, message => frame = GameChecks.RoundTrip(message));
        link.Exchange.Offer(payment, [new EnemyView("A", 10, 0, 0, 0, 0)]);
        var action = new DuelMessage { Kind = DuelKind.Play, Step = frame.Step,
            Slot = (byte)dream, Payment = (byte)(paid + 1) };
        link.Submit(action with { Payment = (byte)(initial.IndexOf(Curl) + 1) });
        Assert(!link.Exchange.Take().HasValue, "wire rejects a skill payment");
        link.Submit(action);
        Assert(link.Exchange.Take() is { } choice && choice.Payment == paid + 1 &&
            payment.TryResolve(dream, false, out _, out _, payment: choice.Payment - 1) &&
            payment.ExhaustView().SequenceEqual([Dream, Cornered]) && payment.Hand.Contains(Awaken),
            "dream consumes selected reward attack");
        link.Exchange.Resolved(action);
        Assert(frame.Payment == paid + 1, "same payment animated");
        var combo = new TurnDeck(new Random(2), Avatar.CeremonialBeast, [Rage, Stamp], 0, 0);
        combo.Begin();
        Play(combo, Stamp);
        Assert(Play(combo, Rage) == new CardEffect(2, Strength: 1, Vulnerable: 2), "brass ring on a reward attack");
        Assert(TurnDeck.MissingQuarters(76,100) == 0 && TurnDeck.MissingQuarters(75,100) == 1 &&
            TurnDeck.MissingQuarters(25,100) == 3 && TurnDeck.MissingQuarters(3, 0) == 0, "damage thresholds");
        var demo = new TurnDeck(new Random(0), null, [Cornered, Horn, Prepare], 0, 0);
        demo.Begin();
        Assert(demo.TryResolve(demo.Hand.ToList().IndexOf(Cornered), true, out _, out var effect, 25, 101)
            && effect == new CardEffect(4, Vulnerable: 1), "cornered");
        Assert(demo.TryResolve(demo.Hand.ToList().IndexOf(Horn), false, out _, out effect) &&
            effect == new CardEffect(2, BreakGuard: true) && demo.Energy == 0, "horn spends two, no single target");
        var only = new TurnDeck(new Random(0), null, [Tactics], 0, 0);
        only.Begin();
        Play(only, Tactics);
        Assert(only.Hand.Count == 0 && only.DiscardCount == 1, "no drawing the resolving card");
        var surge = new TurnDeck(new Random(1), Avatar.WaterfallGiant, Enumerable.Repeat(Tactics, 20), 0, 0);
        surge.Begin();
        Play(surge, Tactics);
        Assert(surge.Hand.Count == 5, "plan replaces itself");
        surge.End();
        surge.Begin();
        Assert(surge.Hand.Count == 7, "plan bonus");
        var full = new TurnDeck(new Random(1), null, Enumerable.Repeat(Tactics, 20), 0, 5);
        full.Begin();
        Play(full, Tactics);
        Assert(full.Hand.Count == 10 && full.DrawCount == 9, "hand cap leaves next card in draw");
        foreach (var card in Enum.GetValues<DrillCard>())
        foreach (bool zh in new[] { true, false })
        {
            var (name, body) = WillCards.Text(card, null, zh);
            Assert(name.Length > 0 && body.Length > 0 && TurnDeck.Cost(card) is >= 0 and <= 2, "bilingual card");
        }
    }

    private static void Campaign()
    {
        foreach (var form in new Avatar?[] { null, Avatar.CeremonialBeast, Avatar.LagavulinMatriarch, Avatar.WaterfallGiant })
        {
            var run = new WillRun(form, new Random(137));
            var random = new Random(94);
            DuelMessage view = default;
            var link = new LoopbackLink(3, packet => view = GameChecks.RoundTrip(packet));
            bool conserved = true, privateDraw = true, playable = true;
            for (int battle = 0; battle < 48; ++battle)
            {
                var deck = run.StartCombat();
                for (int turn = 0; turn < 9; ++turn)
                {
                    deck.Begin();
                    while (deck.HasPlay)
                    {
                        link.Exchange.Offer(deck, [new EnemyView("A", 120, 10, 1, 0, 2)]);
                        var cards = view.Hand!.Concat(view.Discard!).Concat(view.Draw!).Concat(view.Exhaust!);
                        conserved &= cards.Concat(Enumerable.Repeat(Legacy, deck.ActiveLegacies)).Order().SequenceEqual(run.Deck.Order()) && deck.Hand.Count <= 10;
                        privateDraw &= view.Draw!.SequenceEqual(view.Draw!.Order()) &&
                            !ReferenceEquals(view.Hand, deck.Hand);
                        var slots = Enumerable.Range(0, deck.Hand.Count).Where(i => (view.Playable & (1 << i)) != 0).ToArray();
                        if (slots.Length == 0) throw new Exception("No playable slot");
                        link.Submit(new() { Kind = DuelKind.Play, Slot = (byte)slots[random.Next(slots.Length)], Step = view.Step });
                        var command = link.Exchange.Take()!.Value;
                        if (!deck.TryPlay(command.Slot, true, out _)) throw new Exception("Unplayable offer");
                        link.Exchange.Resolved(command);
                        playable &= view.Kind == DuelKind.Resolved && command.Slot == view.Slot;
                    }
                    deck.End();
                    link.Exchange.End();
                    conserved &= deck.DrawCount + deck.DiscardCount + deck.ExhaustCount + deck.ActiveLegacies == run.Deck.Count;
                }
                var offer = run.Victory(battle % 16 == 15 ? RoomType.Boss : battle % 5 == 2 ? RoomType.Elite : RoomType.Monster);
                link.Exchange.OfferReward(run, offer, form);
                link.Submit(new() { Kind = DuelKind.Claim, Step = view.Step, Slot = (byte)random.Next(3) });
                playable &= run.Finish(offer, link.Exchange.Take()!.Value.Slot);
                link.Exchange.End();
            }
            Assert(conserved && run.Deck.Count == 59, "campaign pile and permanent deck conservation");
            Assert(privateDraw, "draw order not exposed");
            Assert(playable, "campaign hands and choices");
        }
    }
}
