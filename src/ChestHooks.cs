using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire;

[HarmonyPatch]
internal static class ChestHooks
{
    private sealed class Ballot(RunState run, TreasureRoom room, WillRun progress, RelicModel item,
        NTreasureRoomRelicCollection collection, DuelSession? duel)
    {
        public readonly ChestRoll Roll = new(item.Rarity);
        public void Resolve() => Roll.Resolve(progress.NextRoll());
        public bool Forwarding;
        public bool Closed;
        public bool Current => !Closed && ReferenceEquals(run.CurrentRoom, room) &&
            GodotObject.IsInstanceValid(collection) && collection.IsInsideTree();

        public async Task Ask(NRun parent, RunSeats? seats, TreasureRoomRelicSynchronizer sync)
        {
            bool take = false;
            try
            {
                take = await TrainingTurn.Contest(parent, seats, duel, item.Id.ToString(),
                    ChestRoll.Price(item.Rarity), () => Current);
            }
            catch (Exception ex) { Log.Warn("[WillOfTheSpire] Chest passed: " + ex.Message); }
            if (!Current) return;
            Roll.Vote(true, take);
            if (!Roll.ClimberVoted) return;
            // The climber clicked before the Will. Submit precisely one native action now.
            Forwarding = true;
            try
            {
                Resolve();
                sync.PickRelicLocally(Roll.GiveToClimber ? 0 : null);
            }
            finally { Forwarding = false; }
        }

        public void Finish(List<RelicPickingResult> results)
        {
            if (!Current || !Roll.Resolved) return;
            Closed = true;
            bool delivered = results.Any(r => r.type != RelicPickingResultType.Skipped &&
                r.player is not null && r.relic?.Id == item.Id);
            int gain = progress.Settle(Roll, delivered);
            if (gain > 0) run.Players[0].RelicGrabBag.Remove(item);
            if (duel is { Connected: true, Exchange: { } exchange })
            {
                exchange.ChestResult(gain);
                exchange.Sync(progress);
            }
            if (NRun.Instance is not { } parent) return;
            bool zh = LocManager.Instance.Language is "zhs" or "zht";
            var caption = WillHud.Caption(parent, 28, true);
            caption.TopLevel = true;
            caption.ZIndex = 140;
            var size = parent.GetViewportRect().Size;
            caption.Position = new(0, size.Y * .16f);
            caption.Size = new(size.X, 100);
            string Move(RelicPickingFightMove move) => !zh ? move.ToString() : move switch
            {
                RelicPickingFightMove.Paper => "布",
                RelicPickingFightMove.Rock => "石头",
                _ => "剪刀"
            };
            string duelText = Roll.WillMove is { } a && Roll.ClimberMove is { } b
                ? zh ? $"意志 · {Move(a)}    小队 · {Move(b)}\n" : $"Will · {Move(a)}    Climber · {Move(b)}\n"
                : "";
            caption.Text = duelText + (gain > 0
                ? zh ? $"意志获得 {gain} 金币" : $"Will gained {gain} gold"
                : zh ? "意志未获得宝箱遗物" : "No relic for the Will");
            var tween = caption.CreateTween();
            tween.TweenInterval(2);
            tween.TweenProperty(caption, "modulate:a", 0, .3);
            tween.TweenCallback(Callable.From(caption.QueueFree));
        }
    }

    private static readonly ConditionalWeakTable<TreasureRoomRelicSynchronizer, Ballot> Active = new();
    private static readonly ConditionalWeakTable<TreasureRoom, object> Seen = new();

    [HarmonyPostfix, HarmonyPatch(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.InitializeRelics))]
    private static void Open(NTreasureRoomRelicCollection __instance, IRunState ____runState)
    {
        if (____runState is not RunState { CurrentRoom: TreasureRoom room, Players.Count: 1 } run ||
            NRun.Instance is not { } parent || RunHooks.ForTreasure(run, out var seats, out var duel) is not { } progress ||
            RunManager.Instance.TreasureRoomRelicSynchronizer is not { CurrentRelics.Count: 1 } sync ||
            ChestRoll.Price(sync.CurrentRelics[0].Rarity) == 0 || !Seen.TryAdd(room, new object())) return;
        var vote = new Ballot(run, room, progress, sync.CurrentRelics[0], __instance, duel);
        Active.AddOrUpdate(sync, vote);
        _ = TaskHelper.RunSafely(vote.Ask(parent, seats, sync));
    }

    [HarmonyPrefix, HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.PickRelicLocally))]
    private static bool Vote(TreasureRoomRelicSynchronizer __instance, ref int? index)
    {
        if (!Active.TryGetValue(__instance, out var vote) || !vote.Current || vote.Forwarding ||
            __instance.CurrentRelics is not { Count: 1 } || index is not (0 or null)) return true;
        if (!vote.Roll.Vote(false, index.HasValue) || vote.Roll.WaitingOnWill) return false;
        vote.Resolve();
        if (!vote.Roll.GiveToClimber) index = null;
        return true;
    }

    // A request to skip is not a payment. Only settle on the native completion event.
    [HarmonyPostfix, HarmonyPatch(typeof(NTreasureRoomRelicCollection), "OnRelicsAwarded")]
    private static void Award(List<RelicPickingResult> results, bool isFinished)
    {
        if (!isFinished || RunManager.Instance.TreasureRoomRelicSynchronizer is not { } sync ||
            !Active.TryGetValue(sync, out var vote)) return;
        Active.Remove(sync);
        try { vote.Finish(results); }
        catch (Exception ex) { Log.Warn("[WillOfTheSpire] Chest completion: " + ex.Message); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.OnRoomExited))]
    private static void Exit(TreasureRoomRelicSynchronizer __instance)
    {
        if (Active.TryGetValue(__instance, out var vote)) vote.Closed = true;
        Active.Remove(__instance);
    }
}
