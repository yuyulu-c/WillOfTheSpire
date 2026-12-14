using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using WillOfTheSpire.Rules;
using WillOfTheSpire.Duel;

namespace WillOfTheSpire;

// Temporary test controls. Await all commands before the game resumes its play phase.
internal static class TrainingTurn
{
    private static bool Legal(Creature? target, ICombatState combat) =>
        target is { IsAlive: true, IsHittable: true } && combat.Enemies.Contains(target);

    internal static string Describe(DrillCard card, bool zh) => card switch
    {
        DrillCard.Rage => zh ? "1 · 暴怒    力量 +1，易伤 +1" : "1 · Rage    +1 Strength, +1 Vulnerable",
        DrillCard.Wall => zh ? "1 · 铁壁    格挡 +10，虚弱 +2" : "1 · Wall    +10 Block, +2 Weak",
        DrillCard.Prepare => zh ? "1 · 蓄势待发    下轮能量 +2，消耗" : "1 · Prepare    +2 energy next round, Exhaust",
        DrillCard.Stamp => zh ? "1 · 催踏    临时力量 +2，易伤 +1" : "1 · Stamp    +2 temp STR, +1 Vulnerable",
        DrillCard.Brake => zh ? "1 · 收步    格挡 +7，虚弱 +1" : "1 · Brake    +7 Block, +1 Weak",
        DrillCard.Charge => zh ? "1 · 冲线    临时力量 +3，清空并封锁本轮格挡，消耗" : "1 · Charge    +3 temp STR, clear and deny Block, Exhaust",
        DrillCard.Awaken => zh ? "1 · 唤醒    临时力量 +3，易伤 +1" : "1 · Awaken    +3 temp STR, +1 Vulnerable",
        DrillCard.Curl => zh ? "1 · 蜷伏    格挡 +8，虚弱 +1" : "1 · Curl    +8 Block, +1 Weak",
        DrillCard.Dream => zh ? "0 · 蓄梦    消耗一张唤醒，下轮多抽 2 张，消耗" : "0 · Dream    Exhaust an Awaken, draw 2 extra next round, Exhaust",
        DrillCard.Surge => zh ? "1 · 喷涌    临时力量 +1 加全部压力，易伤 +1，清空压力" : "1 · Surge    +1 temp STR plus all Pressure, +1 Vulnerable, vent",
        DrillCard.Seal => zh ? "1 · 封阀    格挡 +6，虚弱 +1，压力 +1" : "1 · Seal    +6 Block, +1 Weak, +1 Pressure",
        DrillCard.Vent => zh ? "0 · 紧急泄压    格挡 +4 加压力 ×3，清空压力，消耗" : "0 · Vent    +4 Block plus 3 per Pressure, vent, Exhaust",
        _ => throw new ArgumentOutOfRangeException(nameof(card))
    };

    private static EnemyView[] VisibleEnemies(Creature[] enemies) => enemies.Select(e =>
        new EnemyView(e.Name, e.CurrentHp, e.Block, e.GetPowerAmount<StrengthPower>(),
            e.GetPowerAmount<WeakPower>(), e.GetPowerAmount<VulnerablePower>())).ToArray();

    private static bool Paused(SceneTree tree) =>
        CombatManager.Instance.IsPaused || RunManager.Instance.IsPaused || tree.Paused;

    public static async Task Loopback(ICombatState combat, TurnDeck deck, ulong will)
    {
        var room = NCombatRoom.Instance;
        if (room is null || !room.IsInsideTree())
        {
            Log.Warn("[WillOfTheSpire] Cannot open loopback: no active combat scene.");
            return;
        }
        var manager = CombatManager.Instance;
        var combatId = manager.CurrentCombatId;
        bool Live() => GodotObject.IsInstanceValid(room) && room.IsInsideTree() &&
            manager.CurrentCombatId == combatId && manager.IsInProgress && !manager.IsOverOrEnding &&
            combat.CurrentSide == CombatSide.Player;

        var tree = room.GetTree();
        WillConsole? console = null;
        var link = new LoopbackLink(will, frame => console!.Update(frame));
        console = new WillConsole(room, link.Submit, local: true);
        try
        {
            if (!Live() || !deck.HasPlay)
            {
                Log.Warn($"[WillOfTheSpire] Loopback unavailable: side={combat.CurrentSide}, inProgress={manager.IsInProgress}, hasPlay={deck.HasPlay}");
                return;
            }
            while (Live() && deck.HasPlay)
            {
                // Keep this exact order until the next offer, even if a target dies.
                var targets = combat.Enemies.Where(e => Legal(e, combat)).ToArray();
                if (targets.Length == 0)
                {
                    Log.Info("[WillOfTheSpire] Loopback ended: no legal targets.");
                    return;
                }
                link.Exchange.Offer(deck, VisibleEnemies(targets));
                ulong last = Time.GetTicksMsec();
                while (deck.Active)
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (!Live()) return;
                    ulong now = Time.GetTicksMsec();
                    int oldSeconds = (int)Math.Ceiling(deck.Remaining);
                    if (!Paused(tree)) deck.Tick((now - last) / 1000.0);
                    last = now;
                    if (!deck.Active) return;
                    var next = link.Exchange.Take();
                    if (next is { Kind: DuelKind.Pass }) return;
                    if (!console.Visible)
                    {
                        Log.Warn("[WillOfTheSpire] Loopback panel not visible without a pass.");
                        return;
                    }
                    int seconds = (int)Math.Ceiling(deck.Remaining);
                    if (oldSeconds != seconds) console.Clock(seconds);
                    if (next is not { } command) continue;
                    var target = targets[command.Target];
                    if (deck.TryResolve(command.Slot, Legal(target, combat), out _, out var effect) && effect != default)
                        await Apply(combat, effect, target, Live);
                    break;
                }
            }
        }
        finally
        {
            try { link.Exchange.End(); }
            finally { console.Close(); }
        }
    }

    public static async Task Play(ICombatState combat, TurnDeck deck, DuelSession? duel)
    {
        var exchange = duel?.Exchange;
        var room = NCombatRoom.Instance;
        if (room is null || !room.IsInsideTree()) return;
        var manager = CombatManager.Instance;
        var combatId = manager.CurrentCombatId;
        bool Live() => GodotObject.IsInstanceValid(room) && room.IsInsideTree() &&
            manager.CurrentCombatId == combatId && manager.IsInProgress && !manager.IsOverOrEnding &&
            combat.CurrentSide == CombatSide.Player;

        bool zh = LocManager.Instance.Language is "zhs" or "zht";
        string T(string cn, string en) => zh ? cn : en;
        var tree = room.GetTree();
        var dialog = new AcceptDialog
        {
            Title = T("尖塔意志 · 试战", "Will of the Spire | Drill"),
            Theme = room.Theme, Exclusive = true,
            OkButtonText = exchange is null ? T("结束意志回合", "End Will turn") :
                T("等待尖塔意志出牌", "Waiting for the Will")
        };
        room.AddChild(dialog);
        try
        {
            var content = new VBoxContainer();
            dialog.AddChild(content);
            var status = new Label { CustomMinimumSize = new Vector2(440, 32) };
            var targets = new OptionButton();
            content.AddChild(status);
            content.AddChild(targets);
            int pending = -1;
            var buttons = Enumerable.Range(0, 5).Select(slot =>
            {
                var button = new Button();
                button.Pressed += () => { if (pending < 0) pending = slot; };
                content.AddChild(button);
                return button;
            }).ToArray();

            Creature[] enemies = [];
            Creature? Selected() => targets.Selected >= 0 && targets.Selected < enemies.Length
                ? enemies[targets.Selected] : null;

            void Refresh()
            {
                var last = Selected();
                enemies = combat.Enemies.Where(e => Legal(e, combat)).ToArray();
                targets.Clear();
                for (int i = 0; i < enemies.Length; ++i)
                {
                    var enemy = enemies[i];
                    targets.AddItem($"{i + 1}. {enemy.Name}   HP {enemy.CurrentHp}   " +
                        T("格挡 ", "Block ") + enemy.Block);
                    if (enemy == last) targets.Select(i);
                }
                if (targets.Selected < 0 && enemies.Length > 0) targets.Select(0);
                for (int i = 0; i < buttons.Length; ++i)
                {
                    buttons[i].Visible = i < deck.Hand.Count;
                    if (i >= deck.Hand.Count) continue;
                    buttons[i].Disabled = exchange != null || !deck.CanPlay(i, enemies.Length > 0);
                    buttons[i].Text = Describe(deck.Hand[i], zh);
                }
                if (exchange is null || enemies.Length == 0) return;
                dialog.GetOkButton().Disabled = true;
                targets.Disabled = true;
                exchange.Offer(deck, VisibleEnemies(enemies));
            }

            void Status()
            {
                var time = (int)Math.Ceiling(deck.Remaining);
                status.Text = T($"第 {deck.Round} 轮   能量 {deck.Energy}   抽牌 {deck.DrawCount}   弃牌 {deck.DiscardCount}   {time}s",
                    $"Round {deck.Round}   Energy {deck.Energy}   Draw {deck.DrawCount}   Discard {deck.DiscardCount}   {time}s");
            }

            Refresh();
            if (enemies.Length == 0) return;
            Status();
            dialog.PopupCentered();
            ulong lastTick = Time.GetTicksMsec();
            while (deck.Active && Live() && GodotObject.IsInstanceValid(dialog))
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (!Live() || !GodotObject.IsInstanceValid(dialog) || duel is { Connected: false }) break;
                if (!dialog.Visible)
                {
                    if (exchange is null) break;
                    dialog.PopupCentered();
                }
                ulong now = Time.GetTicksMsec();
                if (!Paused(tree))
                    deck.Tick((now - lastTick) / 1000.0);
                lastTick = now;
                if (!deck.Active) break;
                Status();
                if (exchange is not null)
                {
                    if (exchange.Take() is not { } command) continue;
                    if (command.Kind == DuelKind.Pass) break;
                    targets.Select(command.Target);
                    pending = command.Slot;
                }
                if (pending < 0) continue;

                var target = Selected();
                int index = pending;
                pending = -1;
                if (!deck.TryResolve(index, Legal(target, combat), out _, out var effect))
                {
                    Refresh();
                    if (enemies.Length == 0) break;
                    continue;
                }

                foreach (var button in buttons) button.Disabled = true;
                targets.Disabled = true;
                dialog.GetOkButton().Disabled = true;
                if (effect != default)
                    await Apply(combat, effect, target!, Live);
                if (!Live() || !GodotObject.IsInstanceValid(dialog) || (!dialog.Visible && exchange is null) ||
                    deck.Energy == 0 || deck.Hand.Count == 0) break;
                targets.Disabled = false;
                dialog.GetOkButton().Disabled = false;
                Refresh();
                if (enemies.Length == 0) break;
                lastTick = Time.GetTicksMsec();
            }
        }
        finally
        {
            if (GodotObject.IsInstanceValid(dialog))
            {
                dialog.Hide();
                dialog.QueueFree();
            }
        }
    }

    private static async Task Apply(ICombatState combat, CardEffect effect, Creature target, Func<bool> live)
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
