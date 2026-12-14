using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire;

// Temporary test controls. Await all commands before the game resumes its play phase.
internal static class TrainingTurn
{
    private static bool Legal(Creature? target, ICombatState combat) =>
        target is { IsAlive: true, IsHittable: true } && combat.Enemies.Contains(target);

    public static async Task Play(ICombatState combat, TurnDeck deck)
    {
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
            OkButtonText = T("结束意志回合", "End Will turn")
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
                    buttons[i].Disabled = !deck.CanPlay(i, enemies.Length > 0);
                    buttons[i].Text = deck.Hand[i] switch
                    {
                        DrillCard.Rage => T("1 · 暴怒    力量 +1，易伤 +1", "1 · Rage    +1 Strength, +1 Vulnerable"),
                        DrillCard.Wall => T("1 · 铁壁    格挡 +10，虚弱 +2", "1 · Wall    +10 Block, +2 Weak"),
                        _ => T("1 · 蓄势待发    下轮能量 +2，消耗", "1 · Prepare    +2 energy next round, Exhaust")
                    };
                }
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
            while (deck.Active && Live() && GodotObject.IsInstanceValid(dialog) && dialog.Visible)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (!Live() || !GodotObject.IsInstanceValid(dialog) || !dialog.Visible) break;
                ulong now = Time.GetTicksMsec();
                if (!manager.IsPaused && !RunManager.Instance.IsPaused && !tree.Paused)
                    deck.Tick((now - lastTick) / 1000.0);
                lastTick = now;
                if (!deck.Active) break;
                Status();
                if (pending < 0) continue;

                var target = Selected();
                int index = pending;
                pending = -1;
                if (!deck.TryPlay(index, Legal(target, combat), out var card))
                {
                    Refresh();
                    if (enemies.Length == 0) break;
                    continue;
                }

                foreach (var button in buttons) button.Disabled = true;
                targets.Disabled = true;
                dialog.GetOkButton().Disabled = true;
                if (card != DrillCard.Prepare)
                    await Apply(combat, card, target!, Live);
                if (!Live() || !GodotObject.IsInstanceValid(dialog) || !dialog.Visible ||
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

    private static async Task Apply(ICombatState combat, DrillCard card, Creature target, Func<bool> live)
    {
        var context = new BlockingPlayerChoiceContext();
        if (card == DrillCard.Rage)
        {
            await PowerCmd.Apply<StrengthPower>(context, target, 1, target, null);
            if (live() && Legal(target, combat))
                await PowerCmd.Apply<VulnerablePower>(context, target, 1, target, null);
        }
        else if (card == DrillCard.Wall)
        {
            await CreatureCmd.GainBlock(target, 10m, ValueProp.Unpowered, null);
            if (live() && Legal(target, combat))
                await PowerCmd.Apply<WeakPower>(context, target, 2, target, null);
        }
    }
}
