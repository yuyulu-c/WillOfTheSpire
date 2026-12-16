using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;
using WillOfTheSpire;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Lobby;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;
using Move = MegaCrit.Sts2.Core.Entities.TreasureRelicPicking.RelicPickingFightMove;

internal static partial class Checks
{
    private static void Protection()
    {
        var hit = new DamageResult(null!, ValueProp.Move)
        {
            UnblockedDamage = 5, OverkillDamage = 8, WasTargetKilled = true, BlockedDamage = 4
        };
        Assert(ExpeditionBattle.Protect(hit, 5) && hit.UnblockedDamage == 4 && !hit.WasTargetKilled &&
            hit.OverkillDamage == 0 && hit.BlockedDamage == 4, "only change the lethal portion");
        Assert(!ExpeditionBattle.Protect(hit, 5), "no second modification");
        var last = new DamageResult(null!, ValueProp.Unpowered) { UnblockedDamage = 1, WasTargetKilled = true };
        Assert(ExpeditionBattle.Protect(last, 1) && last.UnblockedDamage == 0, "protect at one HP");
        Assert(TurnDeck.BloodBonus(Sacrifice, 3) == 1 && TurnDeck.BloodBonus(Sacrifice, 0) == 0 &&
            TurnDeck.BloodBonus(Sacrifice, 20) == 4 && TurnDeck.BloodBonus(Sacrifice.Plus(), 12) == 6,
            "actual sacrifice, floor, capped");
        var deck = new TurnDeck(new Random(5), null, [Sacrifice, Sacrifice.Plus(), Defiance.Plus()], 0, 0);
        deck.Begin();
        int blood = deck.Hand.ToList().IndexOf(Sacrifice), plus = deck.Hand.ToList().IndexOf(Sacrifice.Plus());
        int ward = deck.Hand.ToList().IndexOf(Defiance.Plus());
        DuelMessage frame = default;
        var link = new LoopbackLink(4, f => frame = GameChecks.RoundTrip(f));
        var enemy = new EnemyView("A", 9, 0, 0, 0, 0);
        link.Exchange.Offer(deck, [enemy]);
        Assert(!deck.CanPlay(blood, true) && !deck.CanPlay(plus, true) && deck.CanPlay(ward, true), "last enemy");
        var minion = new EnemyView("B", 3, 0, 0, 0, 0, false, true);
        link.Exchange.Offer(deck, [enemy, minion]);
        var action = new DuelMessage { Kind = DuelKind.Play, Step = frame.Step, Extra = 2 };
        link.Submit(action with { Slot = (byte)plus });
        link.Submit(action with { Slot = (byte)blood, Extra = 1 });
        link.Submit(action with { Slot = (byte)ward, Extra = 0, Target = 1 });
        Assert(link.Exchange.Take() is null && deck.Energy == 3 && deck.Hand.Count == 3, "reject killing final primary and duplicate ward");
        link.Submit(action with { Slot = (byte)plus, Target = 1, Extra = 1 });
        Assert(link.Exchange.Take() is { } cmd && deck.TryResolve(cmd.Slot, true, out _, out _) &&
            deck.ExhaustCount == 1 && deck.Energy == 2, "legal secondary sacrifice");
        link.Exchange.Offer(deck, [enemy with { Protected = true }]);
        Assert(!deck.HasPlay, "no extra ward or single target sacrifice");
        link.Exchange.Offer(deck, [enemy]);
        Play(deck, Defiance.Plus());
        Assert(deck.Energy == 1 && deck.ExhaustCount == 2, "upgraded ward cost and exhaust");
    }

    private static void PrivateDraft()
    {
        Room? guest = null;
        var host = new Room(1, 1, packet => guest!.Handle(GameChecks.RoundTrip(packet), 1));
        guest = new Room(2, 1, packet => host.Handle(GameChecks.RoundTrip(packet), 2));
        foreach (bool training in new[] { true, false })
        {
            host.Start(DraftMode.Random, [1,2], training);
            host.Draw();
            guest.Consent();
            host.Consent();
            Assert(host.DuelReady && guest.DuelReady && host.TrainingOnly == training && guest.TrainingOnly == training,
                "both parties agree on training mode");
        }

        DuelMessage frame = default;
        var visible = new List<DuelMessage>();
        var wire = new TurnExchange(55, packet => frame = GameChecks.RoundTrip(packet));
        wire.Observed += visible.Add;
        bool Send(DuelMessage msg, ulong id = 55) => wire.Receive(GameChecks.RoundTrip(msg), id);
        var run = new WillRun(null, new Random(11));
        run.Advance(Region.Overgrowth, [Avatar.TheKin], Avatar.Vantom, []);
        var options = Chapter.Candidates(Region.Hive, Avatar.TheInsatiable).ToArray();
        wire.Choose(new() { Kind = DuelKind.Avatars, Options = options });
        var pick = new DuelMessage { Kind = DuelKind.Pick, Slot = 1, Step = frame.Step };
        Assert(!Send(pick, 54) && !Send(pick with { Slot = 2 }) &&
            !Send(pick with { Kind = DuelKind.Claim }) && !Send(pick with { Kind = DuelKind.Play }),
            "draft rejects wrong peer, slot and phase");
        Assert(Send(pick) && !Send(pick) && wire.Take() is { Slot: 1 } && visible.Count == 0, "private single pick");
        wire.Choose(new() { Kind = DuelKind.Carry, Form = run.Form, Draw = run.Deck.ToArray(), Limit = 5 });
        var mark = new DuelMessage { Kind = DuelKind.Mark, Step = frame.Step, Indices = [10, 0] };
        Assert(!Send(pick) && Send(mark) && !wire.Take().HasValue && wire.Kept.SequenceEqual([0, 10]),
            "retain editable slots");
        Assert(!Send(mark with { Indices = [0, 0] }) && !Send(mark with { Indices = [11] }) &&
            !Send(mark with { Indices = [1, 2, 3, 4, 5, 6] }) && wire.Kept.SequenceEqual([0,10]),
            "invalid carry edits cannot change timeout result");
        Assert(Send(mark with { Kind = DuelKind.Lock, Indices = [5,10] }) && !Send(mark) &&
            wire.Take() is { Kind: DuelKind.Lock }, "lock once");
        run.Advance(Region.Hive, [Avatar.TheInsatiable], options[1], wire.Kept);
        wire.End();
        wire.Sync(run);
        wire.OfferStop(run, new WillRun.Stop(run, Visit.Merchant), run.Form, 75);
        Assert(visible.Count == 1 && visible.Single() is { Kind: DuelKind.Waiting, Form: null, Draw: null } &&
            run.Deck[^1] == Shed && run.Deck.Count == 11, "hidden identity, inventory and inherited special");
        wire.End();
        wire.Reveal(run.Reveal()!.Value);
        Assert(visible.Last() is { Kind: DuelKind.Reveal, Form: Avatar.KaiserCrab }, "first public avatar signal");
        wire.Choose(new() { Kind = DuelKind.Carry, Form = run.Form, Draw = run.Deck.ToArray(), Limit = 8 });
        Assert(Send(mark with { Step = frame.Step, Indices = [1, 2, 3, 4, 5, 6, 7, 8] }) && wire.Kept.Length == 8,
            "third chapter eight");
        wire.End();
        Assert(!Send(mark) && wire.Kept.Length == 8, "timeout keeps last legal snapshot");
    }

    private static void IntentProjection()
    {
        var shown = IntentView.Pack([(IntentType.Attack, "4×2"), (IntentType.Buff, null)]);
        Assert(shown.Attacking && shown.Describe(true) == "攻击 4×2 · 强化" &&
            shown.Describe(false) == "Attack 4×2 · Buff", "localized projected icons");
        Assert(IntentView.Pack([(IntentType.Attack, "12"), (IntentType.Hidden, null)]) == default &&
            IntentView.Pack([(IntentType.Unknown, "123")]) == default, "hidden intent never leaks");
        Assert(IntentView.Pack([(IntentType.Attack, "not a number")]).Amount is null,
            "no arbitrary UI text in intent fields");
        var body = new ClimberView(15, 80, 12, 2);
        var foe = new EnemyView("A", 25, 0, 0, 0, 0);
        var battle = new TurnDeck(new Random(6), null, [Rage], 0, 0);
        battle.Begin();
        DuelMessage view = default;
        var exchange = new TurnExchange(3, frame => view = GameChecks.RoundTrip(frame));
        exchange.Offer(battle, [foe, foe with { Intent = shown }], climber:body);
        Assert(view.Climber == body && view.Enemies![1].Intent == shown &&
            WillPilot.Decide(view) is { Kind: DuelKind.Play, Target: 1 }, "pilot favors a visible attack");
        var room = new Room(1, 1, _ => { });
        room.Start(DraftMode.Random, [1,2]);
        room.Handle(new DraftMessage { Kind = PacketKind.Reply, Version = DraftMessage.Build,
            Revision = room.Revision }, 2);
        room.Draw();
        room.SelectPractice(DrillMode.AgainstWill);
        Assert(room.BindPractice([11], 11) is { Automatic: true, Chapters: true, UsesLoopback: true },
            "new solo mode selects both chapter rules and takeover");
        room.SelectPractice(DrillMode.Expedition);
        Assert(room.BindPractice([11], 11) is { Automatic: false, Chapters: true },
            "manual expedition remains separate");
    }

    private static void Pilot()
    {
        DuelMessage frame = default;
        var wire = new TurnExchange(1, packet => frame = GameChecks.RoundTrip(packet));
        var run = new WillRun(Avatar.TheKin, new Random(110));
        var deck = run.StartCombat();
        deck.Begin();
        EnemyView[] enemies = [new("A", 4, 0, 0, 0, 0, false), new("B", 9, 1, 1, 0, 0)];
        wire.Offer(deck, enemies, run);
        var pass = new DuelMessage { Kind = DuelKind.Pass, Step = frame.Step };
        Assert(wire.Receive(pass, 1), "player action in flight");
        wire.TakeOver();
        wire.TakeOver();
        Assert(wire.Take() is { Kind: DuelKind.Pass } && wire.Take() is null, "accepted player action wins handoff");
        wire.Offer(deck, enemies, run);
        Assert(!wire.Receive(pass with { Step = frame.Step }, 1) && wire.Take() is { Kind: DuelKind.Play } &&
            wire.Take() is null, "late network input cannot control new steps");

        var carry = new TurnExchange(5, packet => frame = GameChecks.RoundTrip(packet));
        carry.Choose(new() { Kind = DuelKind.Carry, Form = run.Form, Draw = run.Deck.ToArray(), Limit = 5 });
        Assert(carry.Receive(new() { Kind = DuelKind.Mark, Indices = [10, 2], Step = frame.Step }, 5),
            "marked before link failure");
        carry.TakeOver();
        Assert(carry.Take() is { Kind: DuelKind.Lock } && carry.Kept.SequenceEqual([2,10]), "preserve manual choices");
        wire.Choose(new() { Kind = DuelKind.Avatars, Options = [Avatar.Queen, Avatar.TestSubject] });
        Assert(wire.Take() is { Kind: DuelKind.Pick, Slot: < 2 }, "legal avatar timeout substitute");
        wire.Choose(new() { Kind = DuelKind.Carry, Form = run.Form, Draw = run.Deck.ToArray(), Limit = 5 });
        Assert(wire.Take() is { Kind: DuelKind.Lock } && wire.Kept.Length == 5 && wire.Kept.Contains(10),
            "autonomous carry includes old special");
        wire.Choose(new() { Kind = DuelKind.Chest, Treasure = "RELIC.TEST", Gain = 40 });
        Assert(wire.Take() is { Kind: DuelKind.Pick }, "autonomous chest");
        var reward = run.Victory(RoomType.Elite);
        wire.OfferReward(run, reward, run.Form);
        Assert(wire.Take() is { Kind: DuelKind.Claim } claim && run.Finish(reward, claim.Slot) && run.Gold == 99,
            "pilot does not change elite rule");
        foreach (var kind in new[] { Visit.Merchant, Visit.Rest })
        {
            var visit = new WillRun.Stop(run, kind);
            for (int i = 0; !visit.Done; i++)
            {
                Assert(i < 9, "pilot must leave shop");
                wire.OfferStop(run, visit, run.Form, 33);
                var cmd = wire.Take()!.Value;
                Assert(visit.Take(cmd.Kind == DuelKind.Claim ? cmd.Slot : null, cmd.Target), "valid pilot service");
            }
        }

        foreach (var avatar in Enum.GetValues<Avatar>())
        {
            var pool = TurnDeck.Starter(avatar).Concat(Enum.GetValues<DrillCard>().Where(c => !AvatarKit.Basic(c)));
            var battle = new TurnDeck(new Random(13), avatar, pool, 0, 1) { SummonAllowed = true };
            for (int round = 0; round < 16; ++round)
            {
                battle.Begin();
                for (int step = 0; battle.HasPlay; ++step)
                {
                    if (step == 40) throw new Exception("Pilot loop");
                    wire.Offer(battle, enemies, run);
                    var cmd = GameChecks.RoundTrip(wire.Take()!.Value);
                    if (cmd.Kind == DuelKind.Keep) Assert(battle.Keep(cmd.Slot), "pilot keep");
                    else
                    {
                        var selected = battle.Hand[cmd.Slot];
                        Assert(cmd.Kind == DuelKind.Play &&
                            battle.TryResolve(cmd.Slot, true, out _, out _, payment:cmd.Payment - 1,
                                second:TurnDeck.TwoTargets(selected) ? -1 : cmd.Extra - 1), "pilot plays through validation");
                        wire.Resolved(cmd);
                    }
                }
                battle.End();
                wire.End();
            }
        }
    }

    private static void Treasure()
    {
        var id = new ModelId("RELIC", "TEST_RELIC");
        var run = new WillRun(null, new Random(70));
        var random = new Random(99);
        DuelMessage frame = default;
        var wire = new TurnExchange(33, packet => frame = GameChecks.RoundTrip(packet));
        var pairs = new HashSet<(Move?, Move?)>();
        foreach (var rarity in Enum.GetValues<RelicRarity>())
        {
            int price = ChestRoll.Price(rarity);
            if (rarity is not (RelicRarity.Common or RelicRarity.Uncommon or RelicRarity.Rare))
            {
                Assert(price == 0, "exclude special chests");
                Reject(() => new ChestRoll(rarity));
                continue;
            }
            wire.Choose(new() { Kind = DuelKind.Chest, Treasure = id.ToString(), Gain = price });
            Assert(ModelId.Deserialize(frame.Treasure!) == id && frame.Gain == price, "exact relic identifier");
            var vote = new DuelMessage { Kind = DuelKind.Pick, Step = frame.Step };
            Assert(!wire.Receive(vote with { Slot = 1 }, 33) && !wire.Receive(vote, 1) && wire.Receive(vote, 33)
                && !wire.Receive(vote, 33) && wire.Take() is { Slot: 0 }, "one chest claim");
            wire.End();
            for (int i = 0; i < 80; ++i)
            {
                var roll = new ChestRoll(rarity);
                int before = run.Gold;
                bool will = (i & 1) > 0, climber = (i & 2) > 0, willFirst = (i & 4) > 0;
                Assert(roll.Vote(willFirst, willFirst ? will : climber) && !roll.Resolve(random) &&
                    !roll.Vote(willFirst, false) && run.Settle(roll, false) == 0, "pending votes never pay");
                Assert(roll.Vote(!willFirst, willFirst ? climber : will) && roll.Resolve(random) &&
                    !roll.Resolve(random), "either vote order resolves exactly once");
                if (will && climber)
                {
                    var pair = (roll.WillMove, roll.ClimberMove);
                    pairs.Add(pair);
                    Assert(pair.Item1 != pair.Item2 && roll.WillWon == (pair is
                        (Move.Rock, Move.Scissors) or (Move.Paper, Move.Rock) or (Move.Scissors, Move.Paper)),
                        "native rock paper scissors");
                }
                else Assert(roll.WillWon == will, "uncontested award or skip");
                Assert(roll.GiveToClimber == (climber && !roll.WillWon), "native pick or skip");
                bool delivered = roll.GiveToClimber || i == 1;
                int gain = run.Settle(roll, delivered);
                Assert(gain == (roll.WillWon && !delivered ? price : 0) && run.Settle(roll, false) == 0 &&
                    run.Gold == before + gain, "confirmed native delivery prevents double reward");
                wire.ChestResult(gain);
            }
        }
        Assert(pairs.Count == 6, "every contest outcome covered");
    }
}
