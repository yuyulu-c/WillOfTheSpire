using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

namespace WillOfTheSpire;

// Only expeditions and drills with timed cards install state. Never key effects by a reusable slot.
[HarmonyPatch]
internal sealed class ExpeditionBattle(ICombatState combat, TurnDeck deck)
{
    private static readonly ConditionalWeakTable<ICombatState, ExpeditionBattle> Battles = new();
    public static ExpeditionBattle Get(ICombatState combat, TurnDeck deck) =>
        Battles.GetValue(combat, c => new(c, deck));

    private sealed class Mark
    {
        public int Film, EbbHits, Weak, NextBlock, NextStrength, NextVulnerable;
        public ThornsPower? Thorns;
        public int AddedThorns, PriorThorns;
        public bool Bait, Ward, Spent;
        public Label? Badge;
    }

    private readonly Dictionary<Creature, Mark> marks = [];
    private readonly HashSet<Creature> summons = [];
    private readonly HashSet<Creature> boosted = [];
    private readonly HashSet<DrillCard> seen = [];
    private Creature? guard, first;
    private int targeted;
    private bool unsupportedSlots;
    private bool Alive(Creature? c) => c is { IsAlive: true } && combat.Enemies.Contains(c);
    private Mark At(Creature c)
    {
        if (!marks.TryGetValue(c, out var m)) marks.Add(c, m = new());
        return m;
    }

    private void Refresh(Creature c, Mark m)
    {
        bool zh = LocManager.Instance.Language is "zhs" or "zht";
        var tags = new List<string>();
        if (m.Ward) tags.Add(zh ? "不屈" : "Defiance");
        if (m.Film > 0) tags.Add((zh ? "薄膜 " : "Film ") + m.Film);
        if (m.Bait) tags.Add(zh ? "诱引" : "Bait");
        if (m.EbbHits > 0) tags.Add((zh ? "退潮 " : "Ebb ") + m.EbbHits);
        if (m.Weak > 0) tags.Add((zh ? "预告虚弱 " : "Weak due ") + m.Weak);
        if (m.NextVulnerable > 0) tags.Add((zh ? "下轮易伤 +" : "Next Vuln +") + m.NextVulnerable);
        if (m.NextBlock > 0) tags.Add((zh ? "下轮格挡 +" : "Next Block +") + m.NextBlock);
        if (m.NextStrength > 0) tags.Add((zh ? "下轮临力 +" : "Next STR +") + m.NextStrength);
        if (guard == c) tags.Add(zh ? "近卫" : "Guard");
        if (tags.Count == 0 || !Alive(c))
        {
            if (GodotObject.IsInstanceValid(m.Badge)) m.Badge!.Hide();
            return;
        }
        var node = NCombatRoom.Instance?.GetCreatureNode(c);
        if (node?.Hitbox is null) return;
        if (!GodotObject.IsInstanceValid(m.Badge)) m.Badge = WillHud.Caption(node, 17, true);
        var label = m.Badge!;
        label.Show();
        label.Text = string.Join("\n", tags);
        var box = node.Hitbox.GetGlobalRect();
        label.Size = new(188, 24 * tags.Count);
        label.GlobalPosition = new(box.GetCenter().X - 94, box.End.Y - label.Size.Y);
    }

    public async Task StartRound()
    {
        guard = first = null;
        seen.Clear();
        boosted.Clear();
        targeted = 0;
        foreach (var (enemy, mark) in marks.ToArray())
        {
            if (!Alive(enemy)) continue;
            var effect = new CardEffect(mark.NextStrength, mark.NextBlock);
            mark.NextBlock = mark.NextStrength = mark.Film = mark.EbbHits = mark.Weak = 0;
            mark.Bait = mark.Ward = mark.Spent = false;
            Refresh(enemy, mark);
            if (effect != default) await Give(enemy, effect);
        }
    }

    private async Task Give(Creature c, CardEffect effect)
    {
        if (!Alive(c)) return;
        await TrainingTurn.Apply(combat, effect, c, () => Alive(c));
        if (effect.TemporaryStrength > 0 && guard is not null && guard != c && Alive(guard) && boosted.Add(c))
            await TrainingTurn.Apply(combat, new(Block: 3), guard, () => Alive(guard));
    }

    public bool CanSummon()
    {
        if (unsupportedSlots || combat.Enemies.Count >= 5 || summons.Count(Alive) >= 2 ||
            combat.Encounter is not { } encounter) return false;
        if (encounter.Slots is not { Count: > 0 }) return true;
        if (combat.Enemies.Count >= encounter.Slots.Count) return false;
        try { return !string.IsNullOrEmpty(encounter.GetNextSlot(combat)); }
        catch (Exception error)
        {
            unsupportedSlots = true;
            Log.Warn("[WillOfTheSpire] Enlist disabled for encounter: " + error.Message);
            return false;
        }
    }

    private async Task Summon()
    {
        if (!CanSummon()) return;
        var follower = (KinFollower)ModelDb.Monster<KinFollower>().ToMutable();
        follower.Index = summons.Count(Alive);
        var encounter = combat.Encounter!;
        string? slot = encounter.Slots is not { Count: > 0 } ? null : encounter.GetNextSlot(combat);
        var unit = await CreatureCmd.Add(follower, combat, CombatSide.Enemy, slot);
        summons.Add(unit);
        var context = new BlockingPlayerChoiceContext();
        if (!unit.IsSecondaryEnemy) await PowerCmd.Apply<MinionPower>(context, unit, 1, unit, null);
        await Give(unit, new(Vulnerable: 1));
    }

    public static bool Protected(Creature enemy) => enemy.CombatState is { } combat &&
        Battles.TryGetValue(combat, out var battle) && battle.marks.TryGetValue(enemy, out var m) &&
        (m.Ward || m.Spent);

    // This hook sees the final recipient after redirection, block and native HP-loss modifiers.
    // Never mark during a preview, intercept Kill/Escape, or replace a monster's own transition.
    internal static bool Protect(DamageResult result, int hp)
    {
        if (hp < 1 || !result.WasTargetKilled || result.UnblockedDamage < hp) return false;
        // ApplyDamageResults receives a struct, but the caller retains its init-only result
        // objects for the death queue and combat log. Update that same result, not a copy.
        SetLoss(result, hp - 1);
        SetExcess(result, 0);
        SetKilled(result, false);
        return true;
    }

    private static Action<DamageResult, T> Setter<T>(string property) =>
        AccessTools.PropertySetter(typeof(DamageResult), property).CreateDelegate<Action<DamageResult, T>>();
    private static readonly Action<DamageResult, int> SetLoss = Setter<int>(nameof(DamageResult.UnblockedDamage));
    private static readonly Action<DamageResult, int> SetExcess = Setter<int>(nameof(DamageResult.OverkillDamage));
    private static readonly Action<DamageResult, bool> SetKilled = Setter<bool>(nameof(DamageResult.WasTargetKilled));

    [HarmonyPrefix, HarmonyPatch(typeof(CreatureCmd), "ApplyDamageResults")]
    private static void BeforeLoss(IRunState runState, ICombatState? combatState, DamageResults results)
    {
        if (combatState is null || !Battles.TryGetValue(combatState, out var fx)) return;
        foreach (var hit in results.AllResults())
        {
            var enemy = hit.Receiver;
            if (!hit.WasTargetKilled || !fx.marks.TryGetValue(enemy, out var mark) || !mark.Ward ||
                !fx.Alive(enemy) || !Hook.ShouldCreatureBeRemovedFromCombatAfterDeath(combatState, enemy) ||
                !Hook.ShouldDie(runState, combatState, enemy, out _) || !Protect(hit, enemy.CurrentHp)) continue;
            mark.Ward = false;
            mark.Spent = true;
            fx.Refresh(enemy, mark);
        }
    }

    private bool paying;
    private Creature? deferred;
    public static bool DelayDeath(ICombatState combat, Creature dead)
    {
        if (!Battles.TryGetValue(combat, out var fx) || !fx.paying) return false;
        fx.deferred ??= dead;
        return true;
    }

    private async Task OfferLife(DrillCard card, Creature source, Creature recipient, CardEffect extra)
    {
        if (!Alive(source) || !Alive(recipient) || recipient == source) return;
        int cost = Math.Min(source.CurrentHp, TurnDeck.BloodPrice(card));
        if (source.CurrentHp <= cost && !combat.Enemies.Any(e => e != source && e.IsAlive && e.IsPrimaryEnemy)) return;
        paying = true;
        try
        {
            var hits = await CreatureCmd.Damage(new BlockingPlayerChoiceContext(), source, cost,
                ValueProp.Unblockable | ValueProp.Unpowered, null, null, null);
            int paid = hits.Where(hit => hit.Receiver == source).Sum(hit => hit.UnblockedDamage);
            await Give(recipient, extra with
            {
                TemporaryStrength = extra.TemporaryStrength + TurnDeck.BloodBonus(card, Math.Min(cost, paid))
            });
        }
        finally
        {
            paying = false;
            var pending = deferred;
            deferred = null;
            if (pending is not null) await TrainingTurn.Legacy(Task.CompletedTask, combat, pending, deck);
        }
    }

    private static async Task PayLife(Creature c)
    {
        if (c.CurrentHp > 1) await CreatureCmd.SetCurrentHp(c, Math.Max(1, c.CurrentHp - 2));
    }

    public async Task DelayedCard(DrillCard card, Creature target)
    {
        if (!Alive(target)) return;
        var mark = At(target);
        if (card.Base() == Reprieve)
        {
            mark.NextVulnerable++;
            await CreatureCmd.Heal(target, card.Upgraded() ? 9 : 6);
        }
        else if (card.Base() == Brambles)
        {
            var ctx = new BlockingPlayerChoiceContext();
            int before = target.GetPowerAmount<ThornsPower>();
            await PowerCmd.Apply<ThornsPower>(ctx, target, card.Upgraded() ? 3 : 2, target, null);
            if (!Alive(target)) return;
            var power = target.GetPower<ThornsPower>();
            if (power is not null)
            {
                if (mark.Thorns != power)
                {
                    mark.PriorThorns = before;
                    mark.AddedThorns = 0;
                    mark.Thorns = power;
                }
                mark.AddedThorns += Math.Max(0, target.GetPowerAmount<ThornsPower>() - before);
            }
            await PowerCmd.Apply<FrailPower>(ctx, target, 3, target, null);
        }
        Refresh(target, mark);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.BeforeSideTurnStart))]
    private static void BeforePreparation(ICombatState combatState, CombatSide side, ref Task __result)
    {
        if (side == CombatSide.Player && Battles.TryGetValue(combatState, out var fx))
            __result = fx.ApplyDue(__result);
    }

    private async Task ApplyDue(Task original)
    {
        await original;
        try
        {
            foreach (var (enemy, mark) in marks.ToArray())
            {
                int due = mark.NextVulnerable;
                if (due == 0 || !Alive(enemy)) continue;
                mark.NextVulnerable = 0;
                await PowerCmd.Apply<VulnerablePower>(new BlockingPlayerChoiceContext(), enemy, due, enemy, null);
                Refresh(enemy, mark);
            }
        }
        catch (Exception e) { Log.Error($"[WillOfTheSpire] Reprieve: {e}"); }
    }

    public async Task Resolve(DrillCard card, CardEffect effect, Creature target, Creature? other,
        Creature[] enemies, bool paid)
    {
        var id = card.Base();
        if (id == DrillCard.Sacrifice && other is not null) { await OfferLife(card, target, other, effect); return; }
        if (id == Enlist) { await Summon(); return; }
        if (id is Horn or Edict)
        {
            var ctx = new BlockingPlayerChoiceContext();
            foreach (var c in enemies.Where(Alive))
            {
                if (id == Edict && c == target && c.Block > 0)
                    await CreatureCmd.LoseBlock(ctx, c, c.Block, c);
                var basic = new CardEffect(TemporaryStrength: card.Upgraded() ? 3 : 2, BreakGuard: id == Horn);
                await Give(c, id == Horn || c == target ? effect : basic);
                if (id == Horn) effect = basic;
            }
            return;
        }
        if (!TurnDeck.NeedsTarget(card) || !Alive(target)) return;
        if (id is Brambles or Reprieve) await DelayedCard(card, target);
        bool single = enemies.Length == 1;
        bool initial = seen.Add(id);
        var mark = At(target);
        if (id == Defiance && !mark.Spent) mark.Ward = true;
        if (id == Peel && mark.Film > 0)
        {
            mark.Film--;
            effect = effect with { TemporaryStrength = effect.TemporaryStrength + 2, Vulnerable = 0 };
        }
        if (id == Glide && initial && deck.Form == Avatar.Vantom) mark.Film++;
        if (id == Shed) mark.Film += card.Upgraded() ? 3 : 2;
        if (id == Hum && initial && deck.Form == Avatar.SoulFysh) mark.Bait = true;
        if (id == Ebb) mark.EbbHits = 2;
        if (id == Sign) mark.Weak++;
        if (id == Etch && initial && deck.Form == Avatar.Aeonglass) mark.NextStrength += 2;
        if (id == Swing) mark.NextBlock += 9;
        if (id == Honor && initial && deck.Form == Avatar.Queen)
        {
            guard = target;
            if (single) effect = effect with { Block = effect.Block + 4 };
        }
        if (id == Overload) await PayLife(target);
        if (id == Grow || (id == Revert && paid)) await CreatureCmd.Heal(target, id == Grow ? 3 : 6);
        if (other is not null && Alive(other))
        {
            if (id == Chorus) await Give(other, new(1));
            if (id == Substitute) await PayLife(other);
            if (id == Swap)
            {
                int moved = Math.Min(target.Block, card.Upgraded() ? 14 : 10);
                if (moved > 0)
                {
                    await CreatureCmd.LoseBlock(new BlockingPlayerChoiceContext(), target, moved, target);
                    await Give(other, new(Block: moved));
                    effect = new(TemporaryStrength: moved / 4);
                }
            }
        }
        // A two-creature action never counts as either of the first two single-target cards.
        if (other is null)
        {
            targeted++;
            if (deck.Form == Avatar.KaiserCrab)
            {
                if (targeted == 1 && single) await Give(target, new(Block: 3));
                else if (targeted == 1) first = target;
                else if (targeted == 2 && first != target && Alive(first))
                {
                    await Give(first!, new(Block: 5));
                    await Give(target, new(1));
                }
            }
            if (deck.Form == Avatar.TestSubject && targeted == 1)
            {
                if (deck.Round % 3 == 0) await CreatureCmd.Heal(target, 5);
                else await Give(target, deck.Round % 3 == 1 ? new(2) : new(Block: 8));
            }
        }
        if (effect != default) await Give(target, effect);
        Refresh(target, mark);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PreloadManager), "GetCombatAssetPaths")]
    private static void AddAssets(IRunState runState, ref IEnumerable<string> __result)
    {
        if (RunHooks.HasEnlist(runState))
            __result = __result.Concat(ModelDb.Monster<KinFollower>().AssetPaths).Distinct();
    }

    // Damage preview may query several times. Consume only when a real hit is received.
    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.ModifyDamage))]
    private static void Film(ICombatState? combatState, Creature? target, ValueProp props, ref decimal __result)
    {
        if (combatState != null && target != null && props.IsPoweredAttack() &&
            Battles.TryGetValue(combatState, out var fx) && fx.marks.TryGetValue(target, out var m) && m.Film > 0)
            __result = Math.Max(0m, __result - 4);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterDamageReceived))]
    private static void ConsumeFilm(ICombatState? combatState, Creature target, ValueProp props)
    {
        if (combatState != null && props.IsPoweredAttack() && Battles.TryGetValue(combatState, out var fx)
            && fx.marks.TryGetValue(target, out var m) && m.Film > 0)
        {
            m.Film--;
            fx.Refresh(target, m);
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterAttack))]
    private static void Attacked(ICombatState combatState, AttackCommand command, ref Task __result)
    {
        if (combatState != null && Battles.TryGetValue(combatState, out var fx))
            __result = fx.OnAttack(__result, command);
    }

    private async Task OnAttack(Task original, AttackCommand attack)
    {
        await original;
        try
        {
            var hit = attack.Results.SelectMany(r => r).Select(r => r.OriginalTarget).Distinct().ToArray();
            if (attack.Attacker is { } carrier && marks.TryGetValue(carrier, out var bait) && bait.Bait && Alive(carrier))
            {
                bait.Bait = false;
                Refresh(carrier, bait);
                foreach (var c in hit.Where(c => c is { IsPlayer: true, IsAlive: true }))
                    await CardPileCmd.AddGeneratedCardToCombat(combat.CreateCard<Dazed>(c.Player!), PileType.Discard, c.Player!);
            }
            foreach (var c in hit)
            {
                if (c is null || !marks.TryGetValue(c, out var mark) || mark.EbbHits <= 0 || !Alive(c)) continue;
                if (--mark.EbbHits == 0 && c.Block > 0)
                    await CreatureCmd.LoseBlock(new BlockingPlayerChoiceContext(), c, c.Block, c);
                Refresh(c, mark);
            }
        }
        catch (Exception e) { Log.Error($"[WillOfTheSpire] Attack effects: {e}"); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnEnd))]
    private static void EndSide(ICombatState combatState, CombatSide side, ref Task __result)
    {
        if (side == CombatSide.Enemy && Battles.TryGetValue(combatState, out var fx))
            __result = fx.EndRound(__result);
    }

    private async Task EndRound(Task original)
    {
        await original;
        try
        {
            guard = null;
            foreach (var (enemy, m) in marks.ToArray())
            {
                // Only remove our extra stacks from the same power instance.
                if (m.Thorns is { } thorns && Alive(enemy) && enemy.GetPower<ThornsPower>() == thorns)
                {
                    int remove = Math.Min(m.AddedThorns, enemy.GetPowerAmount<ThornsPower>() - m.PriorThorns);
                    m.Thorns = null;
                    if (remove > 0) await PowerCmd.ModifyAmount(new BlockingPlayerChoiceContext(), thorns, -remove, enemy, null);
                }
                int weak = m.Weak;
                m.Bait = m.Ward = m.Spent = false;
                m.Weak = m.Film = m.EbbHits = 0;
                Refresh(enemy, m);
                // Expedition is a single-climber drill. Do not infer targets in a larger party.
                if (weak > 0 && Alive(enemy) && combat.Players.Count == 1 && combat.Players[0].Creature.IsAlive)
                    await PowerCmd.Apply<WeakPower>(new BlockingPlayerChoiceContext(), combat.Players[0].Creature,
                        weak, enemy, null);
            }
        }
        catch (Exception e) { Log.Error($"[WillOfTheSpire] Delayed effects: {e}"); }
    }

    public static void Died(ICombatState combat, Creature dead)
    {
        if (!Battles.TryGetValue(combat, out var fx)) return;
        if (fx.guard == dead) fx.guard = null;
        if (fx.first == dead) fx.first = null;
        if (fx.marks.Remove(dead, out var m) && GodotObject.IsInstanceValid(m.Badge)) m.Badge!.QueueFree();
    }
}
