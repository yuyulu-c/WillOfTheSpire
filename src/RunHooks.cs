using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using WillOfTheSpire.Rules;
using WillOfTheSpire.Duel;

namespace WillOfTheSpire;

[HarmonyPatch]
internal static class RunHooks
{
    // Key the opt-in to the exact generated player, never to a process-wide "next run" flag.
    private static readonly ConditionalWeakTable<Player, RunSeats> Pending = new();
    private static readonly ConditionalWeakTable<RunState, RunSeats> Sessions = new();
    private static readonly ConditionalWeakTable<ICombatState, TurnDeck> Decks = new();
    private static readonly ConditionalWeakTable<RunState, WillRun> Progress = new();

    internal static RunSeats? Starting(Player player) =>
        Pending.TryGetValue(player, out var seats) && seats.IsSoloDrill ? seats : null;

    internal static void Restore(RunState state, RunSeats seats, WillRun run, DuelSession? duel)
    {
        Progress.Add(state, run);
        if (duel is null) Sessions.Add(state, seats);
        else
        {
            duel.Run = state;
            duel.Exchange!.Sync(run);
        }
    }

    internal static WillRun? ForCheckpoint(RunState state) =>
        Progress.TryGetValue(state, out var run) && (DuelHooks.ForRun(state) is not null ||
            Sessions.TryGetValue(state, out var seats) && seats.IsSoloDrill) ? run : null;
    private static readonly ConditionalWeakTable<ICombatState, object> Rewarded = new();
    private static readonly ConditionalWeakTable<AbstractRoom, object> Visited = new();
    private static readonly ConditionalWeakTable<NMapScreen, WillConsole> Books = new();
    // Player generation may run after the F8 dialog or selection screen is gone.
    // Read only the matching lobby's decision, never Godot widget state at launch.
    private static readonly ConditionalWeakTable<StartRunLobby, Lobby.Room> SoloRooms = new();

    internal static void BindLobby(StartRunLobby lobby, Lobby.Room room) =>
        SoloRooms.AddOrUpdate(lobby, room);

    [HarmonyPostfix, HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.GeneratePlayers))]
    private static void Generated(StartRunLobby __instance, List<Player> __result)
    {
        RunSeats? seats;
        if (__instance.NetService.Type == NetGameType.Singleplayer)
        {
            if (!SoloRooms.TryGetValue(__instance, out var room) || room.Practice is null)
            {
                Log.Info("[WillOfTheSpire] Normal start: " +
                    (room is null ? "no F8 lobby" : "drill off"));
                return;
            }
            if (__instance.GameMode != GameMode.Standard || __instance.IsCustom)
            {
                Log.Warn($"[WillOfTheSpire] Drill skipped: mode={__instance.GameMode}, custom={__instance.IsCustom}");
                return;
            }
            seats = room.BindPractice(__result.Select(p => p.NetId), __instance.NetService.NetId);
            if (seats is null)
            {
                Log.Warn($"[WillOfTheSpire] Drill skipped: seat mismatch, generated={__result.Count}");
                return;
            }
            Log.Info($"[WillOfTheSpire] Bound drill: {seats.Practice}");
        }
        else seats = SelectHooks.Capture(__instance, __result);
        if (seats is not null)
            Pending.AddOrUpdate(__result[0], seats);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    private static void BeginSolo(RunState state, ref bool shouldSave)
    {
        DuelHooks.Attach(state);
        if (state.Players.Count != 1 || !Pending.TryGetValue(state.Players[0], out var seats) ||
            !seats.IsSoloDrill)
        {
            Log.Info("[WillOfTheSpire] No matching solo drill at run setup.");
            return;
        }

        Pending.Remove(state.Players[0]);
        if (state.GameMode != GameMode.Standard || state.IsCustomGame)
        {
            Log.Warn($"[WillOfTheSpire] Drill skipped at setup: mode={state.GameMode}, custom={state.IsCustomGame}");
            return;
        }
        Sessions.AddOrUpdate(state, seats);
        shouldSave = false;
        CheckpointHooks.Start(state, seats);
        Log.Info($"[WillOfTheSpire] Solo drill: {seats.Practice}. Run saving disabled for this session.");
    }

    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewMultiplayer))]
    private static void Audit(RunState state, StartRunLobby lobby)
    {
        if (state.Players.Count == 0 || !Pending.TryGetValue(state.Players[0], out var seats) ||
            seats.IsSoloDrill) return;
        Pending.Remove(state.Players[0]);
        var roster = seats.Roster;
        if (seats.ProjectClimbers(state.Players, lobby.Players.Select(p => p.id)) is null)
        {
            Log.Warn("[WillOfTheSpire] Seat mismatch; ignoring draft.");
            return;
        }
        Sessions.AddOrUpdate(state, seats);
        Log.Info($"[WillOfTheSpire] Audit only: local={(seats.IsWill ? "Will" : "Climber")} " +
            $"climbers={roster.Climbers.Count} plannedHP={roster.HealthPercent}%");
    }

    internal static WillRun? ForTreasure(RunState run, out RunSeats? seats, out DuelSession? duel)
    {
        Sessions.TryGetValue(run, out seats);
        duel = DuelHooks.ForRun(run);
        if (duel is null && seats is not { IsSoloDrill: true }) return null;
        var form = seats?.Form;
        return Progress.GetValue(run, _ => new WillRun(form, new Random()));
    }

    internal static bool HasEnlist(IRunState state) =>
        state is RunState run && Progress.TryGetValue(run, out var progress) &&
        progress.Deck.Any(c => c.Base() == DrillCard.Enlist);

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterActEntered))]
    private static void Entered(IRunState runState, ref Task __result)
    {
        if (runState is RunState run && (DuelHooks.ForRun(run)?.Expedition == true ||
            (Sessions.TryGetValue(run, out var seats) && seats is { IsSoloDrill: true, Chapters: true })))
            __result = BeginChapter(__result, run);
    }

    private static async Task BeginChapter(Task original, RunState run)
    {
        await original;
        try
        {
            var progress = Progress.GetValue(run, _ => new WillRun(null, new Random()));
            if (progress.RegionPlayed == AvatarKit.RegionOf(run.Act)) return;
            if (NRun.Instance is not { } parent || !parent.IsInsideTree()) return;
            Sessions.TryGetValue(run, out var seats);
            var duel = DuelHooks.ForRun(run);
            if (duel is null && seats is not { IsSoloDrill: true }) return;
            await TrainingTurn.ChapterStart(parent, run, progress, seats, duel);
        }
        catch (Exception error)
        {
            // Never fall back to a boss of this chapter or retain the previous avatar.
            Sessions.Remove(run);
            Log.Error($"[WillOfTheSpire] Expedition suspended for this drill: {error}");
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnStart))]
    private static void AfterPreparation(ICombatState combatState, CombatSide side, ref Task __result)
    {
        if (side != CombatSide.Player || combatState.RunState is not RunState run) return;
        var duel = DuelHooks.ForRun(run);
        Sessions.TryGetValue(run, out var seats);
        if (duel is null && seats is not { IsSoloDrill: true }) return;
        if (RunManager.Instance.NetService.Type != NetGameType.Singleplayer) return;
        __result = TakeTurn(__result, combatState, duel, seats);
    }

    private static async Task TakeTurn(Task preparation, ICombatState combat, DuelSession? duel, RunSeats? seats)
    {
        await preparation;
        try
        {
            if (CombatManager.Instance.IsOverOrEnding || !combat.Enemies.Any(e => e.IsHittable))
            {
                Log.Info("[WillOfTheSpire] Turn skipped: combat ending or no hittable enemy.");
                return;
            }
            var state = (RunState)combat.RunState;
            if (seats?.Chapters == true || duel?.Expedition == true)
            {
                // Some entrances may bypass the normal chapter notification.
                await BeginChapter(Task.CompletedTask, state);
                if ((duel is null && !Sessions.TryGetValue(state, out _)) || !Progress.TryGetValue(state, out var current) ||
                    current.RegionPlayed != AvatarKit.RegionOf(state.Act)) return;
            }
            var run = Progress.GetValue(state, _ => new WillRun(seats?.Form, new Random()));
            var deck = Decks.GetValue(combat, _ => run.StartCombat());
            if (!deck.Begin()) return;
            try
            {
                if (deck.Round == 1) Log.Info($"[WillOfTheSpire] First Will turn: {seats?.Practice.ToString() ?? "Duel"}");
                await TrainingTurn.Play(combat, deck, run, duel, seats);
            }
            finally
            {
                deck.End();
            }
        }
        catch (Exception error)
        {
            Log.Error($"[WillOfTheSpire] Ending drill turn: {error}");
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterDeath))]
    private static void Death(ICombatState? combatState, Creature creature, bool wasRemovalPrevented, ref Task __result)
    {
        if (!wasRemovalPrevented && combatState is not null && creature.IsEnemy && creature.IsMonster &&
            Decks.TryGetValue(combatState, out var deck))
        {
            ExpeditionBattle.Died(combatState, creature);
            deck.MonsterDied();
            if (deck.ActiveLegacies > 0 && !ExpeditionBattle.DelayDeath(combatState, creature))
                __result = TrainingTurn.Legacy(__result, combatState, creature, deck);
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterCombatVictory))]
    private static void Victory(IRunState runState, ICombatState combatState, CombatRoom room, ref Task __result)
    {
        if (runState is not RunState run) return;
        Sessions.TryGetValue(run, out var seats);
        var duel = DuelHooks.ForRun(run);
        if (duel is null && seats is not { IsSoloDrill: true }) return;
        __result = GrantAfterVictory(__result, run, combatState, room, seats, duel);
    }

    private static async Task GrantAfterVictory(Task original, RunState run, ICombatState combat,
        CombatRoom room, RunSeats? seats, DuelSession? duel)
    {
        await original;
        if (!ReferenceEquals(run.CurrentRoom, room) || !Rewarded.TryAdd(combat, new object())) return;
        try
        {
            var progress = Progress.GetValue(run, _ => new WillRun(seats?.Form, new Random()));
            var offer = progress.Victory(room.RoomType);
            try
            {
                if (NCombatRoom.Instance is { } scene && scene.IsInsideTree())
                    await TrainingTurn.Choose(scene, progress, seats, duel,
                        () => ReferenceEquals(run.CurrentRoom, room), offer);
            }
            finally
            {
                // Timeout or an interrupted scene skips only the optional card.
                progress.Finish(offer, null);
                Log.Info($"[WillOfTheSpire] Victory: {room.RoomType}, gold={progress.Gold}, cards={progress.Deck.Count}, relics={progress.Relics.Count}");
            }
        }
        catch (Exception error)
        {
            Log.Error($"[WillOfTheSpire] Ending Will reward: {error}");
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._Input))]
    private static bool MapInput(NMapScreen __instance, RunState ____runState, Godot.InputEvent __0)
    {
        if (__0 is not Godot.InputEventKey { Keycode: Godot.Key.F8, Pressed: true, Echo: false } ||
            !__instance.IsOpen || __instance.IsTraveling || !__instance.IsVisibleInTree() ||
            ____runState is not { } run) return true;
        Sessions.TryGetValue(run, out var seats);
        if (seats is not { IsSoloDrill: true } && DuelHooks.ForRun(run) is null) return true;
        if (CombatManager.Instance.IsInProgress || !__instance.IsTravelEnabled) return true;
        if ((seats?.Chapters == true || DuelHooks.ForRun(run)?.Expedition == true) &&
            (!Progress.TryGetValue(run, out var expedition) || !expedition.Revealed)) return true;
        __instance.GetViewport().SetInputAsHandled();
        if (Books.TryGetValue(__instance, out var previous) && previous.Visible)
        {
            CloseBook(__instance);
            return false;
        }
        try
        {
            var progress = Progress.GetValue(run, _ => new WillRun(seats?.Form, new Random()));
            var book = new WillConsole(__instance, _ => { });
            Books.AddOrUpdate(__instance, book);
            book.ToggleBook(DuelMessage.Book(progress));
        }
        catch (Exception error)
        {
            CloseBook(__instance);
            Log.Error($"[WillOfTheSpire] Deck view: {error}");
        }
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
    private static void CloseBook(NMapScreen __instance)
    {
        if (Books.TryGetValue(__instance, out var book)) book.Close();
        Books.Remove(__instance);
    }

    // AfterRoomEntered still runs behind the map fade. Wait for travel to finish
    // before presenting a timed choice so it doesn't expire behind the transition.
    [HarmonyPostfix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.TravelToMapCoord))]
    private static void Arrived(RunState ____runState, ref Task __result)
    {
        if (____runState is not { } run) return;
        Sessions.TryGetValue(run, out var seats);
        var duel = DuelHooks.ForRun(run);
        if (duel is null && seats is not { IsSoloDrill: true }) return;
        __result = VisitAfterTravel(__result, run, seats, duel);
    }

    internal static async Task VisitAfterTravel(Task original, RunState run, RunSeats? seats, DuelSession? duel)
    {
        await original;
        try
        {
            if (run.CurrentRoom is not (RestSiteRoom or MerchantRoom) ||
                NRun.Instance is not { } parent || !parent.IsInsideTree()) return;
            var room = run.CurrentRoom;
            if (!Visited.TryAdd(room, new object())) return;
            var progress = Progress.GetValue(run, _ => new WillRun(seats?.Form, new Random()));
            var visit = new WillRun.Stop(progress, room is RestSiteRoom ? Visit.Rest : Visit.Merchant);
            await TrainingTurn.Choose(parent, progress, seats, duel,
                () => ReferenceEquals(run.CurrentRoom, room), stop: visit);
        }
        catch (Exception error)
        {
            Log.Error($"[WillOfTheSpire] Ending Will visit: {error}");
        }
    }
}
