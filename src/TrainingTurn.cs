using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;
using WillOfTheSpire.Rules;
using WillOfTheSpire.Duel;

namespace WillOfTheSpire;

// Complete the Will decision, animations and game commands before releasing player control.
internal static class TrainingTurn
{
    private static bool Legal(Creature? target, ICombatState combat) =>
        target is { IsAlive: true, IsHittable: true } && combat.Enemies.Contains(target);

    private static EnemyView[] VisibleEnemies(Creature[] enemies) => enemies.Select(e =>
        new EnemyView(e.Name, e.CurrentHp, e.Block, e.GetPowerAmount<StrengthPower>(),
            e.GetPowerAmount<WeakPower>(), e.GetPowerAmount<VulnerablePower>(), e.IsPrimaryEnemy,
            ExpeditionBattle.Protected(e))
        {
            Intent = IntentView.From(NCombatRoom.Instance?.GetCreatureNode(e))
        }).ToArray();

    private static bool Paused(SceneTree tree) =>
        CombatManager.Instance.IsPaused || RunManager.Instance.IsPaused || tree.Paused;

    // Each mode uses the same decisions and presentation. Loopback also crosses the wire codec.
    private sealed class Channel : IDisposable
    {
        public TurnExchange Exchange { get; }
        public WillConsole Panel { get; }
        private readonly bool remote;
        private readonly DuelSession? session;
        private ulong? automaticSince;
        private LinkPhase controller = LinkPhase.Live;
        public bool Stopped => session is { Disposed: true };
        public bool Suspended => session?.Suspended == true;

        public void Clock(int remaining, bool paused)
        {
            var phase = Suspended ? LinkPhase.Waiting : Exchange.Automatic ? LinkPhase.Delegated : LinkPhase.Live;
            if (phase != controller)
            {
                controller = phase;
                automaticSince = null;
                Panel.ShowController(phase);
            }
            Panel.Clock(remaining);
            Exchange.Clock(remaining, paused, transmit: remote);
        }

        public DuelMessage? Take()
        {
            if (Exchange.Automatic && !Exchange.HasAccepted)
            {
                ulong now = Time.GetTicksMsec();
                automaticSince ??= now;
                if (now - automaticSince < 520) return null;
                automaticSince = null;
            }
            return Exchange.Take();
        }

        public Channel(Control room, RunSeats? seats, DuelSession? duel,
            Func<int, Rect2?>? hitbox = null, string? trail = null)
        {
            session = duel;
            WillConsole? panel = null;
            Action<DuelMessage> submit;
            if (duel?.Exchange is { } exchange)
            {
                Exchange = exchange;
                remote = true;
                submit = _ => { };
            }
            else if (seats is { UsesLoopback: true })
            {
                var loop = new LoopbackLink(seats.Roster.Will, frame =>
                {
                    if (!seats.Automatic || frame.Public) panel!.Update(frame);
                });
                Exchange = loop.Exchange;
                if (seats.Automatic) Exchange.TakeOver();
                submit = loop.Submit;
            }
            else
            {
                ulong will = seats!.Roster.Will;
                Exchange = new(will, frame => panel!.Update(frame));
                submit = command => Exchange.Receive(command, will);
            }
            Panel = panel = new WillConsole(room, submit, hitbox is null ? null : (NCombatRoom)room, hitbox, trail,
                observer: remote || seats?.Automatic == true);
            if (remote) Exchange.Observed += Panel.Update;
        }

        public void Dispose()
        {
            if (remote) Exchange.Observed -= Panel.Update;
            Panel.Close();
        }
    }

    // Choices use the same transport as combat, but only the Will receives the contents.
    private static async Task<DuelMessage?> WaitForChoice(Channel channel, Control parent,
        DuelMessage request, Func<bool> current)
    {
        var tree = parent.GetTree();
        double left = request.Kind == DuelKind.Chest ? 30 : 60;
        channel.Exchange.Choose(request);
        ulong last = Time.GetTicksMsec();
        while (left > 0 && channel.Panel.Visible && current() && !channel.Stopped)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            ulong now = Time.GetTicksMsec();
            bool paused = channel.Suspended || tree.Paused || RunManager.Instance.IsPaused;
            if (!paused) left -= (now - last) / 1000.0;
            last = now;
            channel.Clock((int)Math.Ceiling(Math.Max(0, left)), paused);
            if (paused || (left <= 0 && !channel.Exchange.HasAccepted) || !current() || channel.Stopped) continue;
            if (channel.Take() is { } answer) return answer;
        }
        return null;
    }

    public static async Task ChapterStart(NRun parent, RunState state, WillRun run, RunSeats? seats, DuelSession? duel)
    {
        var act = state.Act;
        var region = AvatarKit.RegionOf(act);
        Avatar[] bosses = act.HasSecondBoss ? [AvatarKit.Boss(act.BossEncounter), AvatarKit.Boss(act.SecondBossEncounter)]
            : [AvatarKit.Boss(act.BossEncounter)];
        var options = Chapter.Candidates(region, bosses);
        var map = NMapScreen.Instance;
        bool restore = map?.IsTravelEnabled == true;
        bool Current() => GodotObject.IsInstanceValid(parent) && NRun.Instance == parent && parent.IsInsideTree() &&
            ReferenceEquals(act, state.Act);
        using var channel = new Channel(parent, seats, duel);
        map?.SetTravelEnabled(false);
        try
        {
            if (duel is not null || seats?.Automatic == true) channel.Panel.WaitingForWill();
            var chosen = options[0];
            if (options.Count > 1)
            {
                var result = await WaitForChoice(channel, parent,
                    new() { Kind = DuelKind.Avatars, Options = options.ToArray() }, Current);
                if (!Current()) return;
                chosen = options[result is { Kind: DuelKind.Pick } command ? command.Slot : run.NextRoll().Next(options.Count)];
            }
            byte limit = region switch { Region.Hive => 5, Region.Glory => 8, _ => 0 };
            if (limit > 0)
            {
                await WaitForChoice(channel, parent, new()
                {
                    Kind = DuelKind.Carry, Draw = run.Deck.ToArray(), Limit = limit, Form = run.Form
                }, Current);
                if (!Current()) return;
            }
            run.Advance(region, bosses, chosen, limit > 0 ? channel.Exchange.Kept : []);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(map) && Current()) map!.SetTravelEnabled(restore);
            channel.Exchange.End();
            if (duel is not null && Current()) channel.Exchange.Sync(run);
        }
    }

    public static async Task<bool> Contest(Control parent, RunSeats? seats, DuelSession? duel,
        string relic, int value, Func<bool> current)
    {
        using var channel = new Channel(parent, seats, duel);
        if (duel is not null || seats?.Automatic == true) channel.Panel.AllowClimberVote();
        try
        {
            var answer = await WaitForChoice(channel, parent, new()
            {
                Kind = DuelKind.Chest, Treasure = relic, Gain = value
            }, current);
            return current() && answer is { Kind: DuelKind.Pick };
        }
        finally { channel.Exchange.End(); }
    }

    public static async Task Play(ICombatState combat, TurnDeck deck, WillRun run, DuelSession? duel, RunSeats? seats)
    {
        var room = NCombatRoom.Instance;
        if (room is null || !room.IsInsideTree()) return;
        var manager = CombatManager.Instance;
        var combatId = manager.CurrentCombatId;
        bool Live() => GodotObject.IsInstanceValid(room) && room.IsInsideTree() &&
            manager.CurrentCombatId == combatId && manager.IsInProgress && !manager.IsOverOrEnding &&
            combat.CurrentSide == CombatSide.Player;

        var tree = room.GetTree();
        var expedition = run.RegionPlayed is not null ? ExpeditionBattle.Get(combat, deck) : null;
        bool enlist = expedition is not null && run.Deck.Any(c => c.Base() == DrillCard.Enlist);
        if (expedition is not null)
        {
            await expedition.StartRound();
            deck.SummonAllowed = enlist && expedition.CanSummon();
        }
        void RefreshField() => deck.RefreshField(combat.Enemies.Count(c => c.IsAlive),
            combat.Encounter?.RoomType is null or RoomType.Boss);
        Creature[] targets = [];
        Rect2? Hitbox(int index) => index < targets.Length && Legal(targets[index], combat)
            ? room.GetCreatureNode(targets[index])?.Hitbox?.GetGlobalRect() : null;
        using var channel = new Channel(room, seats, duel, Hitbox, combat.Players.FirstOrDefault()?.Character.TrailPath);
        var panel = channel.Panel;
        var exchange = channel.Exchange;

        async Task WaitForMotion(ulong duration)
        {
            ulong until = Time.GetTicksMsec() + duration;
            while (Live() && Time.GetTicksMsec() < until)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        try
        {
            if (expedition is not null && run.Reveal() is Avatar avatar)
            {
                exchange.Reveal(avatar);
                await WaitForMotion(1750);
            }
            bool lastAction = false;
            while (Live() && !channel.Stopped && !lastAction)
            {
                RefreshField();
                // Bind target indices to the same creature instances until the next offer.
                targets = combat.Enemies.Where(e => Legal(e, combat)).ToArray();
                if (targets.Length == 0) break;
                var field = VisibleEnemies(targets);
                deck.RefreshTargets(field.Select(e => (e.Hp, e.Primary, e.Protected)));
                if (!deck.HasPlay && run.Potions.Count == 0) break;
                var player = combat.Players[0];
                var body = player.Creature;
                exchange.Offer(deck, field, run, new(body.CurrentHp, body.MaxHp, body.Block,
                    player.PlayerCombatState?.Energy ?? 0));
                if (deck.Round == 1 && deck.Attacks + deck.Skills == 0)
                    Log.Info($"[WillOfTheSpire] Native hand: {deck.Hand.Count} cards, {targets.Length} targets.");
                ulong last = Time.GetTicksMsec();
                while (deck.Active)
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (!Live() || !panel.Visible || channel.Stopped) return;
                    ulong now = Time.GetTicksMsec();
                    bool paused = channel.Suspended || Paused(tree);
                    if (!paused && !panel.Dealing)
                    {
                        // A valid click can be queued just before the next frame reaches zero.
                        // Finish that action once, without issuing a new turn afterward.
                        double elapsed = (now - last) / 1000.0;
                        lastAction = exchange.HasAccepted && elapsed >= deck.Remaining;
                        if (!lastAction) deck.Tick(elapsed);
                    }
                    last = now;
                    if (!deck.Active) return;
                    int seconds = (int)Math.Ceiling(deck.Remaining);
                    channel.Clock(seconds, paused);
                    if (paused || panel.Dealing || channel.Take() is not { } command) continue;
                    if (command.Kind == DuelKind.Pass) return;
                    if (command.Kind == DuelKind.Keep)
                    {
                        deck.Keep(command.Slot);
                        break;
                    }
                    var target = targets[command.Target];
                    if (command.Kind == DuelKind.Drink)
                    {
                        if (run.Drink(command.Slot, Legal(target, combat), out var potion))
                        {
                            try { exchange.PotionUsed(command); }
                            catch (Exception error) { Log.Warn("[WillOfTheSpire] Potion animation: " + error.Message); }
                            await Apply(combat, potion, target, Live);
                            await WaitForMotion(190);
                        }
                        break;
                    }
                    RefreshField();
                    var selected = deck.Hand[command.Slot];
                    bool pair = TurnDeck.TwoTargets(selected);
                    var other = pair && command.Extra > 0 ? targets[command.Extra - 1] : null;
                    if (other is not null && !Legal(other, combat)) break;
                    if (pair && targets.Length != combat.Enemies.Count(e => Legal(e, combat))) break;
                    if (selected.Base() is DrillCard.Sacrifice or DrillCard.Defiance &&
                        !EnemyView.ValidSource(selected, VisibleEnemies(targets), command.Target)) break;
                    if (selected.Base() == DrillCard.Enlist && expedition?.CanSummon() != true)
                    {
                        deck.SummonAllowed = false;
                        break;
                    }
                    if (deck.TryResolve(command.Slot, Legal(target, combat), out var card, out var effect,
                        target.CurrentHp, target.MaxHp, command.Payment - 1, pair ? -1 : command.Extra - 1,
                        targets.Length == 1))
                    {
                        // Presentation failure cannot revoke a legal play or lose its effect.
                        try { exchange.Resolved(command); }
                        catch (Exception error) { Log.Warn("[WillOfTheSpire] Play animation: " + error.Message); }
                        await WaitForMotion(250);
                        if (!Live()) return;
                        if (expedition is not null)
                        {
                            await expedition.Resolve(card, effect, target, other, targets, command.Payment > 0);
                            deck.SummonAllowed = enlist && expedition.CanSummon();
                        }
                        else if (card.Base() is DrillCard.Sacrifice or DrillCard.Defiance)
                            await ExpeditionBattle.Get(combat, deck).Resolve(card, effect, target, other, targets, false);
                        else if (card.Base() is DrillCard.Reprieve or DrillCard.Brambles)
                            await ExpeditionBattle.Get(combat, deck).DelayedCard(card, target);
                        else if (card.Base() == DrillCard.Horn)
                        {
                            foreach (var enemy in targets)
                            {
                                if (!Live() || !Legal(enemy, combat)) continue;
                                await Apply(combat, effect, enemy, Live);
                                // Brass Ring applies once, not once per enemy.
                                effect = new(TemporaryStrength: card.Upgraded() ? 3 : 2, BreakGuard: true);
                            }
                        }
                        else if (effect != default) await Apply(combat, effect, target, Live);
                    }
                    break;
                }
            }
        }
        finally
        {
            exchange.End();
            if (duel is not null) exchange.Sync(run);
            await WaitForMotion(290);
        }
    }

    public static async Task Choose(Control parent, WillRun run, RunSeats? seats, DuelSession? duel,
        Func<bool> current, Spoils? offer = null, WillRun.Stop? stop = null)
    {
        using var channel = new Channel(parent, seats, duel);
        var tree = parent.GetTree();
        var exchange = channel.Exchange;
        try
        {
            if (duel is not null || seats?.Automatic == true) channel.Panel.WaitingForWill();
            double left = stop?.Limit ?? 30;
            if (stop is null) exchange.OfferReward(run, offer!, run.Form);
            else exchange.OfferStop(run, stop, run.Form, stop.Limit);
            ulong last = Time.GetTicksMsec();
            while (left > 0 && channel.Panel.Visible && !channel.Stopped)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (!channel.Panel.Visible || !current()) break;
                ulong now = Time.GetTicksMsec();
                bool paused = channel.Suspended || tree.Paused || RunManager.Instance.IsPaused;
                if (!paused) left -= (now - last) / 1000.0;
                last = now;
                if (left <= 0 && !exchange.HasAccepted) break;
                int seconds = (int)Math.Ceiling(Math.Max(0, left));
                channel.Clock(seconds, paused);
                if (paused || channel.Take() is not { } command) continue;
                int? slot = command.Kind == DuelKind.Claim ? command.Slot : null;
                bool settled = stop is null ? run.Finish(offer!, slot) : stop.Take(slot, command.Target);
                if (settled && slot.HasValue && !exchange.Automatic)
                {
                    try { exchange.Receipt(command, run); }
                    catch (Exception error) { Log.Warn("[WillOfTheSpire] Receipt animation: " + error.Message); }
                    if (stop is null || stop.Done)
                    {
                        double delay = slot == WillRun.Stop.Forge ? 1.05 : .62;
                        await tree.ToSignal(tree.CreateTimer(delay), SceneTreeTimer.SignalName.Timeout);
                    }
                }
                if (stop is null || stop.Done || left <= 0) break;
                exchange.OfferStop(run, stop, run.Form, seconds);
            }
        }
        finally
        {
            stop?.Take(null);
            exchange.End();
            if (duel is not null) exchange.Sync(run);
        }
    }

    internal static async Task Legacy(Task original, ICombatState combat, Creature dead, TurnDeck deck)
    {
        await original;
        if (!dead.IsDead || !deck.TriggerLegacy()) return;
        try
        {
            // Set the latch before HP loss. A secondary death cannot start a chain.
            var survivors = combat.Enemies.Where(e => e != dead && e.IsAlive).ToArray();
            if (survivors.Length == 0) return;
            var context = new BlockingPlayerChoiceContext();
            int stacks = deck.ActiveLegacies;
            await CreatureCmd.Damage(context, survivors, 2m * stacks,
                ValueProp.Unblockable | ValueProp.Unpowered, null, null, null);
            foreach (var enemy in survivors)
                if (enemy.IsAlive && combat.Enemies.Contains(enemy))
                    await PowerCmd.Apply<StrengthPower>(context, enemy, stacks, enemy, null);
        }
        catch (Exception e) { Log.Error($"[WillOfTheSpire] Legacy: {e}"); }
    }

    internal static async Task Apply(ICombatState combat, CardEffect effect, Creature target, Func<bool> live)
    {
        var context = new BlockingPlayerChoiceContext();
        bool Valid() => live() && Legal(target, combat);
        if (effect.Strength > 0 && Valid())
            await PowerCmd.Apply<StrengthPower>(context, target, effect.Strength, target, null);
        if (effect.TemporaryStrength > 0 && Valid())
            await PowerCmd.Apply<FlexPotionPower>(context, target, effect.TemporaryStrength, target, null);
        if (effect.BreakGuard && Valid())
        {
            if (target.Block > 0)
                await CreatureCmd.LoseBlock(context, target, target.Block, target);
            if (Valid()) await PowerCmd.Apply<NoBlockPower>(context, target, 1, target, null);
        }
        if (effect.Block > 0 && Valid() && !target.HasPower<NoBlockPower>())
            await CreatureCmd.GainBlock(target, (decimal)effect.Block, ValueProp.Unpowered, null);
        if (effect.Weak > 0 && Valid())
            await PowerCmd.Apply<WeakPower>(context, target, effect.Weak, target, null);
        if (effect.Vulnerable > 0 && Valid())
            await PowerCmd.Apply<VulnerablePower>(context, target, effect.Vulnerable, target, null);
    }
}
