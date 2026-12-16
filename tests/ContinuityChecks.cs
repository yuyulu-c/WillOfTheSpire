using System.Runtime.CompilerServices;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;

internal static partial class Checks
{
    private static void NativeQueues()
    {
        var patch = new Harmony("WillOfTheSpire.Tests.OfflineQueueLogging");
        var quiet = new HarmonyMethod(typeof(Checks), nameof(SkipQueueLogging));
        try
        {
            var type = typeof(ActionQueueSet);
            patch.Patch(type.GetConstructors().Single(), transpiler: quiet);
            patch.Patch(AccessTools.Method(type, nameof(ActionQueueSet.PauseAllPlayerQueues)), transpiler: quiet);
            patch.Patch(AccessTools.Method(type, nameof(ActionQueueSet.UnpauseAllPlayerQueues)), transpiler: quiet);
            ExerciseQueues();
        }
        finally { patch.UnpatchAll(patch.Id); }
    }

    // Test process only: Logger's static initializer calls Godot.OS before an
    // engine exists. Skip just the logger constructor and Debug calls, not queues.
    private static IEnumerable<CodeInstruction> SkipQueueLogging(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            if (op.operand is MethodBase method && method.DeclaringType == typeof(MegaCrit.Sts2.Core.Logging.Logger)
                && method.Name is ".ctor" or "Debug" && method.GetParameters().Length == 2)
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(op);
                yield return new CodeInstruction(OpCodes.Pop);
                yield return new CodeInstruction(method.IsConstructor ? OpCodes.Ldnull : OpCodes.Pop);
            }
            else yield return op;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ExerciseQueues()
    {
        // Offline fixtures contain IDs only. Never construct these players in the mod.
        Player Fixture(ulong id)
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            AccessTools.Field(typeof(Player), "<NetId>k__BackingField").SetValue(player, id);
            return player;
        }
        for (int size = 2; size <= 4; size++)
        {
            var members = new ulong[] { 91, 23, 81, 19 }[..size];
            var players = members.Reverse().Select(Fixture).ToArray();
            var seats = members.Select(id => new Seat(id, true)).ToArray();
            foreach (var will in members)
            {
                var run = RunSeats.Bind(will, seats, members, members[0], false)!;
                var party = run.ProjectClimbers(players, members)!;
                Assert(party.Select(p => p.NetId).SequenceEqual(members.Where(id => id != will)) &&
                    players.Select(p => p.NetId).SequenceEqual(members.Reverse()), "stable projection, original players intact");
                Assert(run.ProjectClimbers(players, members.Append(99UL)) is null &&
                    run.ProjectClimbers(players, members.Skip(1).Append(99UL)) is null &&
                    run.ProjectClimbers([.. players.Skip(1), players[^1]], members) is null, "late seat changes refused");
                var queues = new ActionQueueSet(party);
                queues.PauseAllPlayerQueues();
                Assert(party.All(p => queues.ActionQueueIsPaused(p.NetId)), "all climber queues paused");
                bool missing = false;
                try { queues.ActionQueueIsPaused(will); }
                catch (InvalidOperationException) { missing = true; }
                Assert(missing, "Will has no action queue");
                queues.UnpauseAllPlayerQueues();
                Assert(party.All(p => !queues.ActionQueueIsPaused(p.NetId)) && queues.IsEmpty,
                    "no ghost actions after resume");
            }
        }
    }

    private static void PulseRecovery()
    {
        const ulong id = 0x1234_5678_9000_AAAA;
        var authority = new DuelPulse(88, id);
        var remote = new DuelPulse(77, 0);
        DuelMessage Pulse(long time) => GameChecks.RoundTrip(authority.Tick(time)!.Value);
        DuelMessage Echo(DuelMessage ping) => GameChecks.RoundTrip(remote.Reply(ping, 77)!.Value);
        var first = Pulse(0);
        var play = GameChecks.RoundTrip(new DuelMessage { Kind = DuelKind.Play, Session = id, Step = 5, Slot = 1 });
        Assert(authority.Phase == LinkPhase.Waiting && !authority.Accepts(play, 88) &&
            remote.Reply(first, 88) is null && remote.Tick(0) is null, "no input until both peers are bound");
        var echo = Echo(first);
        Assert(remote.Reply(first, 77) is null && authority.Tick(1999) is null &&
            !authority.Recover(echo, 66, 30) && !authority.Recover(echo with { Session = id - 1 }, 88, 40),
            "rate, replay, sender and session");
        Assert(authority.Recover(echo, 88, 50) && authority.Accepts(play, 88) &&
            !authority.Accepts(play with { Session = id - 1 }, 88) && !authority.Accepts(play, 77) &&
            !authority.Accepts(echo, 88), "only live peer commands");
        var second = Pulse(2000);
        Assert(!authority.Recover(Echo(second), 88, 2100), "normal heartbeat doesn't reset current UI");
        var old = Echo(Pulse(4000));
        Pulse(6000);
        Pulse(8100);
        Assert(authority.Phase == LinkPhase.Waiting && !authority.Accepts(play, 88) &&
            !authority.Recover(old, 88, 8110), "short outage stops decisions and rejects delayed heartbeat");
        var recent = Echo(Pulse(10_200));
        Assert(authority.Recover(recent, 88, 10_300) && !authority.Recover(recent, 88, 10_301), "only one reissue");
        var delayed = Echo(Pulse(12_300));
        var now = Pulse(31_000);
        Assert(authority.Phase == LinkPhase.Delegated && !authority.Recover(delayed, 88, 31_001) &&
            !authority.Accepts(play, 88), "long frame cannot authenticate a response from before suspension");
        Assert(authority.Recover(Echo(now), 88, 31_002) && authority.Phase == LinkPhase.Live, "original connection returns");
        var late = Echo(Pulse(33_100));
        authority.Close();
        Assert(!authority.Recover(late, 88, 33_200) && authority.Tick(37_000) is null &&
            !authority.Accepts(play, 88), "closed service can never regain control");
    }

    private static void LiveRecovery()
    {
        List<DuelMessage> log = [];
        var exchange = new TurnExchange(4, frame => log.Add(GameChecks.RoundTrip(frame)));
        var run = new WillRun(Avatar.CeremonialBeast, new Random(10));
        var shop = new WillRun.Stop(run, Visit.Merchant);
        exchange.OfferStop(run, shop, run.Form, 84);
        exchange.TakeOver();
        exchange.Clock(70, true);
        Assert(exchange.Take() is null, "AI cannot act while paused");
        exchange.Clock(70, false);
        var paid = exchange.Take()!.Value;
        Assert(paid.Kind == DuelKind.Claim && shop.Take(paid.Slot, paid.Target), "AI buys once");
        exchange.RestoreControl();
        exchange.Receipt(paid, run);
        Assert(log.Last().Kind == DuelKind.Receipt, "return preserves the receipt already in flight");
        exchange.OfferStop(run, shop, run.Form, 69);
        var stale = log.Last();
        exchange.TakeOver();
        exchange.Clock(55, false);
        exchange.RestoreControl();
        var same = log[^2];
        Assert(!exchange.Automatic && same.Step > stale.Step && same.Sold == shop.Sold && same.Seconds == 55 &&
            same.Gold == run.Gold && same.Hand!.SequenceEqual(stale.Hand!) &&
            !exchange.Receive(paid with { Step = same.Step }, 4) &&
            !exchange.Receive(new() { Kind = DuelKind.Pass, Step = stale.Step }, 4), "no old clicks, refunds or rerolls");
        exchange.End();
        exchange.Choose(new() { Kind = DuelKind.Carry, Limit = 5, Form = run.Form, Draw = run.Deck.ToArray() });
        var mark = new DuelMessage { Kind = DuelKind.Mark, Step = log.Last().Step, Indices = [5, 1] };
        Assert(exchange.Receive(mark, 4), "mark before loss");
        exchange.TakeOver();
        exchange.Clock(29, true);
        exchange.RestoreControl();
        var carry = log[^2];
        Assert(carry.Indices!.SequenceEqual(new byte[] { 1, 5 }) && carry.Seconds == 29 &&
            log.Last().Paused && !exchange.Receive(mark with { Step = carry.Step }, 4), "marked choice stays frozen");
        exchange.Clock(29, false);
        var locked = mark with { Kind = DuelKind.Lock, Step = log[^2].Step };
        Assert(exchange.Receive(locked, 4), "manual choice accepted");
        exchange.TakeOver();
        exchange.RestoreControl();
        Assert(exchange.Take()?.Kind == DuelKind.Lock && exchange.Take() is null, "accepted action survives exactly once");
        exchange.End();
        exchange.Sync(run);
        int before = log.Count;
        exchange.TakeOver();
        exchange.RestoreControl();
        Assert(log.Count == before + 2 && log[^2].Kind == DuelKind.Waiting && log.Last().Kind == DuelKind.Library &&
            log.Last().Draw!.SequenceEqual(run.Deck), "idle recovery restores private book, not a stale shop");
    }
}
