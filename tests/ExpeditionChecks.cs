using MegaCrit.Sts2.Core.Rooms;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

internal static partial class Checks
{
    private static void Chapters()
    {
        var all = Enum.GetValues<Avatar>();
        var cases = new (Region Region, Avatar[] Pool, int Cards)[]
        {
            (Region.Overgrowth, all[..3], 11), (Region.Underdocks, all[3..6], 11),
            (Region.Hive, all[6..9], 9), (Region.Glory, all[9..], 8)
        };
        foreach (var (region, pool, size) in cases)
        foreach (var boss in pool)
        {
            var choices = Chapter.Candidates(region, boss);
            Assert(choices.Count == 2 && !choices.Contains(boss), "exclude actual boss");
            foreach (var avatar in choices)
            {
                var kit = AvatarKit.For(avatar);
                Assert(kit.Inherit(region, null, [], []).Length == size && TurnDeck.Starter(avatar).Length == size,
                    "matching act starter");
                if (region == Region.Glory)
                    Assert(Chapter.Candidates(region, boss, avatar).Single() == pool.Except([boss, avatar]).Single(),
                        "forced remaining avatar");
            }
        }
        var run = new WillRun(null, new Random(80));
        Reject(() => run.Advance(Region.Overgrowth, [Avatar.TheKin], Avatar.TheKin, []));
        run.Advance(Region.Underdocks, [Avatar.SoulFysh], Avatar.LagavulinMatriarch, []);
        Assert(run.Deck.Count == 11 && run.Gold == 119 && run.Deck[0] == Awaken, "new avatar and bonus");
        new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Forge, 0);
        new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Potion);
        var spoils = run.Victory(RoomType.Elite);
        run.Finish(spoils, 0);
        var prior = run.Deck.ToArray();
        Reject(() => run.Advance(Region.Hive, [Avatar.KaiserCrab], Avatar.TheInsatiable, [0,0]));
        Reject(() => run.Advance(Region.Hive, [Avatar.KaiserCrab], Avatar.TheInsatiable, [0,1,2,3,4,5]));
        Assert(run.Deck.SequenceEqual(prior) && run.Gold == 119, "reject carry atomically");
        run.Advance(Region.Hive, [Avatar.KaiserCrab], Avatar.TheInsatiable, [0,4,5,10,11]);
        Assert(run.Deck.Count == 14 && run.Deck.Skip(9).SequenceEqual([Hunger.Plus(), Hunger, Sand, Dream, prior[11]]),
            "transform basics, preserve upgrades and old specials");
        run.Advance(Region.Glory, [Avatar.TestSubject, Avatar.Aeonglass], Avatar.Queen, [0,1,2,3,4,9,12,13]);
        Assert(run.Deck.Count == 16 && run.Deck[13] == Order.Plus() && run.Deck[14] == Dream &&
            run.Deck[15] == prior[11] && run.Potions.Count == 1 && run.Relics.Count == 1 && run.Gold == 159,
            "carry only selected copies, preserve inventory");
        Reject(() => run.Advance(Region.Glory, [Avatar.Aeonglass], Avatar.Queen, []));
        Assert(run.StartCombat().Form == Avatar.Queen, "new relic replaces old");
    }

    private static void Routes()
    {
        var all = Enum.GetValues<Avatar>();
        int route = 0;
        foreach (var a in all[..6])
        foreach (var b in all[6..9])
        foreach (var c in all[9..])
        {
            var rng = new Random(++route);
            var run = new WillRun(null, rng);
            var first = a <= Avatar.Vantom ? Region.Overgrowth : Region.Underdocks;
            foreach (var (region, avatar, pool, limit) in new[]
            {
                (first, a, first == Region.Overgrowth ? all[..3] : all[3..6], 0),
                (Region.Hive, b, all[6..9], 5),
                (Region.Glory, c, all[9..], 8)
            })
            {
                var bosses = pool.Where(other => other != avatar).Take(limit == 8 ? 2 : 1).ToArray();
                var carry = Enumerable.Range(0, run.Deck.Count).Reverse().Take(limit).ToArray();
                run.Advance(region, bosses, avatar, carry);
                Assert(!run.Revealed && run.Reveal() == avatar && run.Revealed && run.Reveal() is null,
                    "each avatar revealed once per chapter");
                new WillRun.Stop(run, Visit.Rest).Take(WillRun.Stop.Forge, 0);
                var deck = run.StartCombat();
                DuelMessage view = default;
                var loop = new LoopbackLink(33, packet => view = GameChecks.RoundTrip(packet));
                deck.SummonAllowed = true;
                EnemyView[] targets = [new("A", 18, 0, 0, 0, 0), new("B", 30, 0, 0, 0, 0)];
                for (int round = 1; round <= 5; round++)
                {
                    deck.Begin();
                    for (int step = 0; deck.HasPlay; ++step)
                    {
                        if (step > 50) throw new Exception("Non-terminating play sequence");
                        loop.Exchange.Offer(deck, targets, run);
                        if (view.KeepOptions != 0)
                        {
                            int keep = Enumerable.Range(0, deck.Hand.Count).First(i => (view.KeepOptions & (1 << i)) != 0);
                            loop.Submit(new() { Kind = DuelKind.Keep, Step = view.Step, Slot = (byte)keep });
                            if (loop.Exchange.Take() is not { } kept || !deck.Keep(kept.Slot))
                                throw new Exception("Invalid retain offer");
                            continue;
                        }
                        var slots = Enumerable.Range(0, deck.Hand.Count).Where(i => (view.Playable & (1 << i)) != 0).ToArray();
                        int slot = slots[rng.Next(slots.Length)];
                        var card = view.Hand![slot];
                        int paid = Enumerable.Range(0, deck.Hand.Count)
                            .FirstOrDefault(i => i != slot && TurnDeck.ValidPayment(card, deck.Hand[i], avatar), -1);
                        loop.Submit(new() { Kind = DuelKind.Play, Step = view.Step, Slot = (byte)slot,
                            Payment = (byte)(paid + 1), Extra = (byte)(TurnDeck.TwoTargets(card) ? 2 : 0) });
                        if (loop.Exchange.Take() is not { } cmd ||
                            !deck.TryResolve(cmd.Slot, true, out var played, out _, payment:cmd.Payment - 1) || played != card)
                            throw new Exception("Offer and simulation disagreed on " + card);
                        loop.Exchange.Resolved(cmd);
                    }
                    deck.End();
                    var cards = deck.Hand.Concat(deck.DrawView()).Concat(deck.ExhaustView()).Concat(deck.DiscardView())
                        .Concat(Enumerable.Repeat(Legacy, deck.ActiveLegacies));
                    Assert(deck.Round == round && deck.Form == avatar && cards.Order().SequenceEqual(run.Deck.Order()),
                        "all copies conserved across rounds");
                }
                run.Finish(run.Victory(RoomType.Monster), 0);
            }
        }
        Assert(route == 54, "all avatar routes");
    }

    private static void TacticsChecks()
    {
        foreach (var recipe in Enum.GetValues<Tactic>())
            Assert(Enum.GetValues<Avatar>().Count(a => TurnDeck.Recipe(a) == recipe) == 3,
                "three avatars per recipe");
        foreach (var id in Enum.GetValues<Avatar>())
        {
            var deck = new TurnDeck(new Random(17), id, Enumerable.Repeat(Tactics, 22), 0, 0);
            deck.Begin();
            bool trim = TurnDeck.Recipe(id) == Tactic.Trim;
            Assert(deck.TryResolve(0, false, out _, out _, payment:1) == trim, "only trim can exhaust");
            if (!trim) Play(deck, Tactics);
            switch (TurnDeck.Recipe(id))
            {
                case Tactic.Trim:
                    Assert(deck.Hand.Count == 6 && deck.ExhaustCount == 1, "trim payment before draw");
                    break;
                case Tactic.Plan:
                    Assert(deck.Hand.Count == 5, "plan one now");
                    deck.End();
                    deck.Begin();
                    Assert(deck.Hand.Count == (id == Avatar.LagavulinMatriarch ? 8 : 7), "plan stacks with light sleep");
                    break;
                case Tactic.Press:
                    Assert(deck.Hand.Count == 6 && deck.KeepOptions == 0, "press without prior attack");
                    break;
                case Tactic.Dispatch:
                    DuelMessage frame = default;
                    var link = new TurnExchange(50, f => frame = GameChecks.RoundTrip(f));
                    EnemyView[] enemies = [new("target", 30, 0, 0, 0, 0)];
                    link.Offer(deck, enemies);
                    var keep = new DuelMessage { Kind = DuelKind.Keep, Step = frame.Step, Slot = 4 };
                    Assert(frame.KeepOptions == 48 && !deck.TryPlay(1, false, out _) &&
                        !link.Receive(keep with { Slot = 0 }, 50) && !link.Receive(keep with { Slot = 32 }, 50) &&
                        !link.Receive(keep, 49) && !deck.Keep(1), "only new draws eligible");
                    Assert(link.Receive(GameChecks.RoundTrip(keep), 50) && !link.Receive(keep, 50) &&
                        deck.Keep(link.Take()!.Value.Slot) && deck.Retained == 16, "keep exact duplicate once");
                    Play(deck, Tactics);
                    link.Offer(deck, enemies);
                    Assert(frame.Retained == 8 && frame.KeepOptions == 96 &&
                        link.Receive(GameChecks.RoundTrip(keep with { Step = frame.Step, Slot = byte.MaxValue }), 50)
                        && deck.Keep(link.Take()!.Value.Slot), "skip second retain, preserve the first");
                    deck.End();
                    Assert(deck.Hand.Count == 1 && deck.DiscardCount == 8, "retain outside discard");
                    deck.Begin();
                    Assert(deck.Hand.Count == 6 && deck.Retained == 0, "keep lasts one round");
                    deck.End();
                    Assert(deck.Hand.Count == 0, "expires after one turn");
                    break;
            }
        }
    }

    private static void KitChecks()
    {
        var stand = new TurnDeck(new Random(5), null, [LastStand.Plus()], 0, 0);
        stand.Begin();
        stand.RefreshField(2, false);
        Assert(!stand.HasPlay, "requires one survivor");
        stand.RefreshField(1, true);
        Assert(!stand.TryPlay(0, true, out _) && stand.Energy == 3, "boss exclusion");
        stand.RefreshField(1, false);
        Assert(Play(stand, LastStand.Plus()) == new CardEffect(6, Vulnerable: 1) &&
            stand.ExhaustCount == 1, "last stand effect");
        var demo = new TurnDeck(new Random(1), Avatar.KnowledgeDemon, [Sign, Wall, Rage], 0, 0);
        demo.Begin();
        Play(demo, Sign);
        Assert(demo.CostNow(Wall) == 0 && demo.CostNow(Rage) == 1 && demo.Energy == 1, "annotation discount");
        Play(demo, Wall);
        Assert(!demo.Discount && demo.Energy == 1, "discount consumed once");
        var kin = new TurnDeck(new Random(1), Avatar.TheKin, [Enlist], 0, 0);
        kin.Begin();
        Assert(!kin.CanPlay(0,true) && !kin.TryPlay(0,true,out _), "summon disabled on full field");
        kin.SummonAllowed = true;
        Play(kin, Enlist);
        kin.End();
        kin.MonsterDied();
        kin.MonsterDied();
        kin.Begin();
        Assert(kin.Energy == 4, "kin only once per round");
        var sink = new TurnDeck(new Random(8), Avatar.TheInsatiable, [Sink, Sand, Hunger, Wall, Wall], 0, 0);
        sink.Begin();
        var before = sink.Hand.ToList();
        int a = before.IndexOf(Sand), b = before.IndexOf(Hunger), slot = before.IndexOf(Sink);
        Assert(!sink.TryResolve(slot, true, out _, out _, payment:a, second:a) &&
            sink.Hand.SequenceEqual(before), "reject duplicate exhaust slot");
        Assert(sink.TryResolve(slot, true, out _, out var sum, payment:a, second:b) &&
            sum.Block == 12 && sink.ExhaustCount == 3 && sink.Hand.Count == 2, "pay two before drawing");
        var hungry = new TurnDeck(new Random(2), Avatar.TheInsatiable, Enumerable.Repeat(Sand, 9), 0, 0);
        hungry.Begin();
        Play(hungry, Sand);
        Assert(hungry.Hand.Count == 5, "first basic exhaust draws one");
        Play(hungry, Sand);
        Assert(hungry.Hand.Count == 4, "no second trigger");
        var pair = new TurnDeck(new Random(0), Avatar.TheKin, [Chorus], 0, 0);
        pair.Begin();
        DuelMessage frame = default;
        var wire = new LoopbackLink(25, packet => frame = GameChecks.RoundTrip(packet));
        wire.Exchange.Offer(pair, [new("a", 20, 0, 0, 0, 0), new("b", 20, 0, 0, 0, 0)]);
        var play = new DuelMessage { Kind = DuelKind.Play, Step = frame.Step, Slot = 0, Target = 0 };
        wire.Submit(play);
        wire.Submit(play with { Extra = 1 });
        Assert(wire.Exchange.Take() is null, "two targets cannot be the same");
        wire.Submit(play with { Extra = 2 });
        Assert(wire.Exchange.Take() is { Extra: 2 }, "secondary creature survived codec");
        foreach (var avatar in Enum.GetValues<Avatar>())
        {
            var kit = AvatarKit.For(avatar);
            foreach (var id in new[] {kit.Attack, kit.Skill, kit.Special})
            foreach (var card in new[] {id, id.Plus()})
            {
                var deck = new TurnDeck(new Random(5), avatar, [card, Stamp, Seal], 0, 0) { SummonAllowed = true };
                deck.Begin();
                int index = deck.Hand.ToList().IndexOf(card);
                wire.Exchange.Offer(deck, [new("A", 30, 0, 0, 0, 0)]);
                var command = new DuelMessage { Kind = DuelKind.Play, Step = frame.Step, Slot = (byte)index };
                if (id is Dream or Shed) command.Payment = (byte)(deck.Hand.ToList().IndexOf(Stamp) + 1);
                wire.Submit(command);
                Assert(wire.Exchange.Take() is { } cmd &&
                    deck.TryResolve(index, true, out var actual, out _, payment:cmd.Payment-1, alone:true) &&
                    actual == card && deck.Energy == 3 - TurnDeck.Cost(card), "starter card wire and payment");
            }
        }
    }
}
