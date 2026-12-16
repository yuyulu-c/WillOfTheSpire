using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;

namespace WillOfTheSpire.Duel;

[HarmonyPatch]
internal static class DuelHooks
{
    private static DuelSession? current;

    internal static DuelSession? ForRun(RunState state) =>
        current is { Exchange: not null, Disposed: false } session && ReferenceEquals(state, session.Run)
            ? session : null;

    public static WillConsole? Console => current?.Console;

    [HarmonyPrefix, HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.SetReady))]
    private static bool Ready(StartRunLobby __instance, bool ready) =>
        !ready || SelectHooks.CanReady(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.BeginRun))]
    private static bool Start(NCharacterSelectScreen __instance)
    {
        var lobby = __instance.Lobby;
        if (lobby is null) return true;
        if (ReferenceEquals(current?.Lobby, lobby)) return false;
        var seats = SelectHooks.Pair(lobby);
        if (seats is null) return true;

        Close();
        current = new DuelSession(__instance, lobby, seats);
        // Keep vanilla selection and transition on the climber only. The Will's screen
        // continues pumping the original lobby service while the console is open.
        return !seats.IsWill;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NGame), nameof(NGame.StartNewMultiplayerRun))]
    private static bool Route(NGame __instance, StartRunLobby lobby, List<Player> players,
        IReadOnlyList<ActModel> acts, IReadOnlyList<ModifierModel> modifiers, string seed,
        int ascensionLevel, ref Task<RunState> __result)
    {
        if (current is not { Exchange: not null } session || !ReferenceEquals(session.Lobby, lobby))
            return true;
        if (session.Seats.ProjectClimbers(players, lobby.Players.Select(p => p.id)) is not [var chosen] ||
            chosen.NetId != lobby.NetService.NetId)
        {
            Close();
            throw new InvalidOperationException("Duel roster changed before launch.");
        }
        // Never mutate a multiplayer Player's NetId. Build the sole real player with
        // the same identity as the game's new singleplayer service.
        var climber = Player.CreateForNewRun(chosen.Character, chosen.UnlockState,
            NetSingleplayerGameService.defaultNetId);
        session.SelectedClimber = climber;
        __result = StartClimb(__instance, session, climber, acts, modifiers, seed, ascensionLevel);
        return false;
    }

    private static async Task<RunState> StartClimb(NGame game, DuelSession session,
        Player climber, IReadOnlyList<ActModel> acts, IReadOnlyList<ModifierModel> modifiers,
        string seed, int ascension)
    {
        try
        {
            return await game.StartNewSingleplayerRun(climber, false, acts, modifiers, seed,
                GameMode.Standard, false, ascension);
        }
        catch
        {
            if (ReferenceEquals(session, current)) Close();
            throw;
        }
    }

    internal static void Attach(RunState state)
    {
        if (current is not { Exchange: not null, Run: null } session) return;
        if (state.Players.Count != 1 || !ReferenceEquals(state.Players[0], session.SelectedClimber))
        {
            Log.Warn("[WillOfTheSpire] Climber mismatch; closing duel transport.");
            Close();
            return;
        }
        session.Run = state;
        CheckpointHooks.Start(state, session.Seats);
        Log.Info("[WillOfTheSpire] Duel attached: one climber, no Will entity.");
    }

    internal static DuelSession? Launching(Player player) =>
        current is { Exchange: not null, Run: null, Disposed: false } duel &&
        ReferenceEquals(duel.SelectedClimber, player) ? duel : null;

    [HarmonyPostfix, HarmonyPatch(typeof(NRun), nameof(NRun._Process))]
    private static void Update()
    {
        if (current is { Exchange: not null, Run: not null } session) session.Pump();
    }

    [HarmonyPrefix, HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.CleanUp))]
    private static void KeepLink(StartRunLobby __instance, ref bool disconnectSession)
    {
        if (current is not { Exchange: not null } session || !ReferenceEquals(session.Lobby, __instance))
            return;
        if (session.Run is not null || session.SelectedClimber is not null) disconnectSession = false;
        else if (disconnectSession) Close();
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    private static void Finish()
    {
        if (current is { Exchange: not null, Run: not null }) Close();
    }

    public static void LeaveSelection()
    {
        if (current?.Console is not null) Close();
    }

    private static void Close()
    {
        var old = current;
        current = null;
        old?.Dispose();
    }
}
