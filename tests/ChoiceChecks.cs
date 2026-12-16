using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

internal static partial class Checks
{
    private static void ChoiceViews()
    {
        foreach (byte limit in new byte[] { 5, 8 })
        foreach (var order in Enum.GetValues<DeckOrder>())
        foreach (bool reverse in new[] { false, true })
        {
            var inventory = Enumerable.Range(0, 44).Select(i => i % 3 == 0 ? Wall : Rage.Plus()).ToArray();
            var offer = GameChecks.RoundTrip(new DuelMessage
            {
                Kind = DuelKind.Carry, Form = Avatar.CeremonialBeast, Limit = limit,
                Draw = inventory, Step = 15, Seconds = 47
            });
            var log = new List<DuelMessage>();
            var carry = new CarrySelection(offer, m => log.Add(GameChecks.RoundTrip(m)));
            var entries = PileEntry.List(offer, WillPile.Carry, order, reverse, true, true);
            Assert(entries.Length == 44 && entries.All(e => e.Card == inventory[e.Slot]), "carry scrolled deck mapping");
            int[] slots = entries.TakeLast(limit).Select(e => e.Slot).ToArray();
            foreach (int slot in slots) Assert(carry.Toggle(slot) && carry.Selected(slot), "mark original slot");
            Assert(!carry.Toggle(-1) && !carry.Toggle(44) && !carry.Toggle(entries[0].Slot) &&
                carry.Count == limit && log.Count == limit, "full selection and invalid clicks are ignored");
            Assert(carry.Toggle(slots[0]) && carry.Toggle(entries[0].Slot), "change a mark after sorting");
            var newest = log.Last();
            Assert(newest.Kind == DuelKind.Mark && newest.Step == offer.Step &&
                newest.Indices!.Select(i => (int)i).SequenceEqual(slots.Skip(1).Append(entries[0].Slot).Order()),
                "submit normalized slot order");
            carry.Lock();
            carry.Lock();
            Assert(log.Count == limit + 3 && log.Last().Kind == DuelKind.Lock && !carry.Toggle(slots[1]),
                "lock once and reject late clicks");
        }
        var empty = new List<DuelMessage>();
        new CarrySelection(new() { Kind = DuelKind.Carry, Limit = 5, Draw = [Rage] }, empty.Add).Lock();
        Assert(empty.Single().Indices!.Length == 0, "empty inheritance allowed");
        var costs = new DuelMessage { Hand = [Dream, Stamp, Brake, Horn, Brake.Plus()] };
        Assert(HandMotion.Payments(costs, 0, -1) == 10, "Dream highlights only attacks");
        costs.Hand[0] = Shed;
        Assert(HandMotion.Payments(costs, 0, -1) == 22, "Shed highlights only basic copies");
        costs.Hand[0] = Sink;
        Assert(HandMotion.Payments(costs, 0, 1) == 28, "Sink excludes itself and the first payment");
    }

    private static void Receipts()
    {
        var log = new List<DuelMessage>();
        var loop = new LoopbackLink(77, log.Add);
        var exchange = loop.Exchange;
        int projections = 0;
        exchange.Observed += _ => projections++;
        foreach (var (visit, slot) in new (Visit, byte)[]
        {
            (Visit.Victory, 2), (Visit.Rest, 1), (Visit.Rest, WillRun.Stop.Potion),
            (Visit.Merchant, WillRun.Stop.Potion), (Visit.Merchant, WillRun.Stop.Forge),
            (Visit.Merchant, WillRun.Stop.Power), (Visit.Merchant, 0)
        })
        {
            var run = new WillRun(Avatar.CeremonialBeast, new Random(61));
            var store = visit == Visit.Victory ? null : new WillRun.Stop(run, visit);
            var spoils = store is null ? run.Victory(MegaCrit.Sts2.Core.Rooms.RoomType.Elite) : null;
            if (store is null) exchange.OfferReward(run, spoils!, run.Form);
            else exchange.OfferStop(run, store, run.Form, store.Limit);
            var view = log.Last();
            var pick = new DuelMessage { Kind = DuelKind.Claim, Slot = slot, Step = view.Step,
                Target = slot == WillRun.Stop.Forge ? (byte)3 : (byte)0 };
            exchange.Receipt(pick, run);
            loop.Submit(pick);
            loop.Submit(pick);
            exchange.Receipt(pick, run);
            Assert(log.Last().Kind == DuelKind.Reward, "no acknowledgement before claim is consumed");
            var command = exchange.Take()!.Value;
            Assert(exchange.Take() == null && command.Slot == slot &&
                (store is null ? run.Finish(spoils!, slot) : store.Take(slot, command.Target)), "one valid settlement");
            int before = log.Count;
            exchange.Receipt(command, run);
            exchange.Receipt(command, run);
            var ack = log.Last();
            Assert(log.Count == before + 1 && ack.Kind == DuelKind.Receipt && ack.Step == view.Step + 1 &&
                ack.Slot == slot && ack.Target == command.Target && projections == 0 &&
                ack.Bottle == (slot == WillRun.Stop.Potion ? run.Potions.Single() : (Brew?)null),
                "one private receipt with actual potion or forge target");
            exchange.End();
            projections = 0;
        }
        foreach (var bad in new DuelMessage[]
        {
            new() { Kind = DuelKind.Receipt, Slot = WillRun.Stop.Potion },
            new() { Kind = DuelKind.Receipt, Slot = WillRun.Stop.Potion, Bottle = (Brew)44 },
            new() { Kind = DuelKind.Receipt, Slot = 4, Bottle = Brew.Might },
            new() { Kind = DuelKind.Receipt, Slot = 8 }
        })
        {
            try { GameChecks.RoundTrip(bad); }
            catch (InvalidDataException) { Assert(true, "invalid receipt rejected"); continue; }
            throw new Exception("Invalid receipt accepted");
        }
    }

    private static void FinalAction()
    {
        var log = new List<DuelMessage>();
        var visible = new List<DuelMessage>();
        var loop = new LoopbackLink(37, log.Add);
        var exchange = loop.Exchange;
        exchange.Observed += visible.Add;
        var run = new WillRun(null, new Random(73));
        var rest = new WillRun.Stop(run, Visit.Rest);
        Assert(rest.Take(WillRun.Stop.Potion), "obtain a test potion");
        var deck = run.StartCombat();
        deck.Begin();
        exchange.Offer(deck, [new EnemyView("A", 21, 0, 0, 0, 0)], run);
        var drink = new DuelMessage { Kind = DuelKind.Drink, Step = log.Last().Step };
        exchange.Clock(1, true, transmit: false);
        loop.Submit(drink);
        Assert(!exchange.HasAccepted && run.Potions.Count == 1 && log.Count == 1, "local frozen click does not commit");
        exchange.Clock(1, false, transmit: false);
        Assert(log.Count == 2 && log.Last().Step > drink.Step && log.Last().Seconds == 1,
            "local resume reissues the same belt without extra tick traffic");
        drink.Step = log.Last().Step;
        loop.Submit(drink);
        exchange.PotionUsed(drink);
        Assert(exchange.HasAccepted && log.Last().Kind == DuelKind.Turn, "do not flash on input alone");
        exchange.Clock(0, false);
        exchange.TakeOver();
        var settled = exchange.Take()!.Value;
        Assert(!exchange.HasAccepted && settled.Kind == DuelKind.Drink && run.Drink(settled.Slot, true, out _),
            "an accepted final click survives a deadline and handoff");
        exchange.PotionUsed(settled);
        exchange.PotionUsed(settled);
        Assert(run.Potions.Count == 0 && exchange.Take() is null && log.Count == 3 &&
            log.Last().Kind == DuelKind.PotionUsed && visible.Count == 2 && visible.Last().Kind == DuelKind.PotionUsed &&
            visible.Last().Belt is null && visible.Last().Deck is null, "one public potion flash, no extra inventory payload");
        foreach (var bad in new[] { log.Last() with { Slot = 3 }, log.Last() with { Target = 16 } })
        {
            try { GameChecks.RoundTrip(bad); }
            catch (InvalidDataException) { Assert(true, "bad potion animation rejected"); continue; }
            throw new Exception("Invalid potion animation accepted");
        }
    }

    private static void ClockRecovery()
    {
        const ulong will = 43;
        var log = new List<DuelMessage>();
        var visible = new List<DuelMessage>();
        var exchange = new TurnExchange(will, m => log.Add(GameChecks.RoundTrip(m)));
        exchange.Observed += visible.Add;
        bool Send(DuelMessage msg, ulong sender = will) => exchange.Receive(GameChecks.RoundTrip(msg), sender);
        var run = new WillRun(Avatar.CeremonialBeast, new Random(44));
        exchange.Choose(new() { Kind = DuelKind.Carry, Draw = run.Deck.ToArray(), Form = run.Form, Limit = 5 });
        uint step = log.Last().Step;
        Assert(log.Last().Seconds == 60, "initial carry clock");
        var refresh = new DuelMessage { Kind = DuelKind.Refresh, Step = step };
        var mark = new DuelMessage { Kind = DuelKind.Mark, Step = step, Indices = [10, 2] };
        Assert(Send(mark) && !Send(refresh, 42) && !Send(refresh with { Step = step + 1 }), "refresh requires sender and step");
        exchange.Clock(47, false);
        exchange.Clock(47, false);
        exchange.Clock(51, false);
        Assert(log.Count == 2 && log.Last() is { Kind: DuelKind.Clock, Seconds: 47, Paused: false },
            "no repeated ticks or clock extension");
        exchange.Clock(47, true);
        Assert(log.Last().Paused && log.Count == 3, "pause edge without a second change");
        Assert(Send(refresh) && log.Count == 5 && log.Last().Paused && log.Last().Seconds == 47,
            "recover a paused choice");
        var recovered = log[^2];
        Assert(recovered.Kind == DuelKind.Carry && recovered.Step > step && recovered.Seconds == 47 &&
            recovered.Indices!.SequenceEqual(new byte[] { 2, 10 }) && visible.Count == 0,
            "restore marks privately without replenishing time");
        Assert(!Send(mark) && !Send(refresh), "invalidated old token cannot overwrite marks");
        exchange.Clock(47, false);
        Assert(!log.Last().Paused && log.Count == 6, "resume edge");
        var selection = new CarrySelection(recovered, m => Assert(Send(m), "recovered decision accepted"));
        Assert(selection.Selected(2) && selection.Selected(10) && selection.Toggle(2), "restored marks remain editable");
        selection.Lock();
        Assert(!Send(refresh with { Step = recovered.Step }) && exchange.Take() is { Kind: DuelKind.Lock } &&
            exchange.Kept.SequenceEqual([10]), "refresh cannot discard a pending action");
        foreach (var indices in new byte[][] { [1, 1], [55], [0, 1, 2, 3, 4, 5] })
        {
            try { GameChecks.RoundTrip(recovered with { Indices = indices }); }
            catch (InvalidDataException) { Assert(true, "invalid recovery marks rejected"); continue; }
            throw new Exception("Bad restored mark accepted");
        }

        exchange.Choose(new() { Kind = DuelKind.Chest, Treasure = "RELIC.TEST", Gain = 40 });
        var chest = log.Last();
        Assert(chest.Seconds == 30, "chest uses its own deadline");
        exchange.Clock(17, true);
        var inFlight = new DuelMessage { Kind = DuelKind.Pick, Step = chest.Step, Slot = 0 };
        Assert(!Send(inFlight) && exchange.Take() == null, "in-flight click does not settle a paused decision");
        exchange.Clock(17, false);
        Assert(log[^2] is { Kind: DuelKind.Chest, Seconds: 17, Gain: 40 } &&
            log[^2].Step > chest.Step && !Send(inFlight), "resume restores controls on the same treasure");
        exchange.Clock(0, false);
        Assert(!Send(inFlight with { Step = log.Last().Step }) && !Send(refresh with { Step = log.Last().Step }),
            "timeout closes both action and refresh");
        exchange.End();

        var store = new WillRun.Stop(run, Visit.Merchant);
        exchange.OfferStop(run, store, run.Form, 90);
        var shop = log.Last();
        Assert(Send(new() { Step = shop.Step, Kind = DuelKind.Claim, Slot = WillRun.Stop.Forge, Target = 3 }) &&
            exchange.Take() is { } upgrade && store.Take(upgrade.Slot, upgrade.Target), "buy once before refresh");
        exchange.OfferStop(run, store, run.Form, 78);
        var receipt = log.Last();
        exchange.Clock(39, false);
        Assert(Send(refresh with { Step = receipt.Step }), "refresh store");
        var stock = log[^2];
        Assert(stock.Seconds == 39 && stock.Gold == 39 && stock.Sold == receipt.Sold && stock.Draw![3].Upgraded() &&
            stock.Hand!.SequenceEqual(receipt.Hand!) && stock.Bottle == receipt.Bottle && stock.Relic == receipt.Relic,
            "no reroll, refund or forged-card rollback");
        Assert(!Send(new() { Step = stock.Step, Kind = DuelKind.Claim, Slot = WillRun.Stop.Forge, Target = 4 }),
            "sold service blocked after recovery");
        exchange.End();
        Assert(!Send(refresh with { Step = log.Last().Step }), "no reopening a closed decision");

        var deck = run.StartCombat();
        deck.Begin();
        exchange.Offer(deck, [new EnemyView("A", 37, 0, 0, 0, 0)], run);
        var battle = log.Last();
        int publicCount = visible.Count;
        exchange.Clock(19, false);
        Assert(Send(refresh with { Step = battle.Step }), "refresh active battle");
        var hand = log[^2];
        Assert(hand.Step > battle.Step && hand.Seconds == 19 && !hand.Shuffled && hand.Energy == battle.Energy &&
            hand.Hand!.SequenceEqual(battle.Hand!) && hand.Draw!.SequenceEqual(battle.Draw!) &&
            hand.Deck!.SequenceEqual(battle.Deck!) && publicCount == visible.Count, "same hand, no second deal or observer replay");
        exchange.TakeOver();
        Assert(!Send(refresh with { Step = hand.Step }) && exchange.Take() != null && exchange.Take() == null,
            "previous controller cannot steal an automatic decision");
    }
}
