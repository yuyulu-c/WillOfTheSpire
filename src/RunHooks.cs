using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Runs;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire;

[HarmonyPatch]
internal static class RunHooks
{
    // Key the opt-in to the exact generated player, never to a process-wide "next run" flag.
    private static readonly ConditionalWeakTable<Player, RunSeats> Pending = new();
    private static readonly ConditionalWeakTable<RunState, RunSeats> Sessions = new();
    private static readonly ConditionalWeakTable<ICombatState, TurnDeck> Decks = new();

    [HarmonyPostfix, HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.GeneratePlayers))]
    private static void Generated(StartRunLobby __instance, List<Player> __result)
    {
        var seats = SelectHooks.Capture(__instance, __result);
        if (seats is not null)
            Pending.AddOrUpdate(__result[0], seats);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    private static void BeginSolo(RunState state, ref bool shouldSave)
    {
        if (state.Players.Count != 1 || !Pending.TryGetValue(state.Players[0], out var seats) ||
            !seats.IsSoloDrill || state.GameMode != GameMode.Standard || state.IsCustomGame) return;

        Pending.Remove(state.Players[0]);
        Sessions.AddOrUpdate(state, seats);
        shouldSave = false;
        Log.Info("[WillOfTheSpire] Solo drill active. Run saving disabled for this session.");
    }

    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewMultiplayer))]
    private static void Audit(RunState state, StartRunLobby lobby)
    {
        if (state.Players.Count == 0 || !Pending.TryGetValue(state.Players[0], out var seats) ||
            seats.IsSoloDrill) return;
        Pending.Remove(state.Players[0]);
        var roster = seats.Roster;
        var ids = state.Players.Select(p => p.NetId).ToHashSet();
        if (state.Players.Count != roster.Climbers.Count + 1 ||
            !ids.SetEquals(roster.Climbers.Append(roster.Will)) ||
            !ids.SetEquals(lobby.Players.Select(p => p.id)))
        {
            Log.Warn("[WillOfTheSpire] Seat mismatch; ignoring draft.");
            return;
        }
        Sessions.AddOrUpdate(state, seats);
        Log.Info($"[WillOfTheSpire] Audit only: local={(seats.IsWill ? "Will" : "Climber")} " +
            $"climbers={roster.Climbers.Count} plannedHP={roster.HealthPercent}%");
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnStart))]
    private static void AfterPreparation(ICombatState combatState, CombatSide side, ref Task __result)
    {
        if (side != CombatSide.Player || combatState.RunState is not RunState run ||
            !Sessions.TryGetValue(run, out var seats) || !seats.IsSoloDrill ||
            RunManager.Instance.NetService.Type != NetGameType.Singleplayer) return;
        __result = TakeTurn(__result, combatState);
    }

    private static async Task TakeTurn(Task preparation, ICombatState combat)
    {
        await preparation;
        try
        {
            if (CombatManager.Instance.IsOverOrEnding || !combat.Enemies.Any(e => e.IsHittable)) return;
            var deck = Decks.GetValue(combat, _ => new TurnDeck(new Random()));
            if (!deck.Begin()) return;
            try { await TrainingTurn.Play(combat, deck); }
            finally { deck.End(); }
        }
        catch (Exception error)
        {
            Log.Error($"[WillOfTheSpire] Ending drill turn: {error}");
        }
    }
}
