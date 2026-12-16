using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using WillOfTheSpire.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Entities.Players;
using WillOfTheSpire.Rules;
using WillOfTheSpire.Duel;

namespace WillOfTheSpire;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    public static void Initialize()
    {
        var harmony = new Harmony("WillOfTheSpire");
        harmony.CreateClassProcessor(typeof(SelectHooks)).Patch();
        harmony.CreateClassProcessor(typeof(RunHooks)).Patch();
        harmony.CreateClassProcessor(typeof(DuelHooks)).Patch();
        harmony.CreateClassProcessor(typeof(ExpeditionBattle)).Patch();
        harmony.CreateClassProcessor(typeof(ChestHooks)).Patch();
        harmony.CreateClassProcessor(typeof(WillCards)).Patch();
        harmony.CreateClassProcessor(typeof(WillGrid)).Patch();
        harmony.CreateClassProcessor(typeof(DetachedScreens)).Patch();
        harmony.CreateClassProcessor(typeof(CheckpointHooks)).Patch();
        Log.Info($"[WillOfTheSpire] 0.10.0 / {ModHelper.GetGameVersion()} / F8: lobby preview");
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen))]
internal static class SelectHooks
{
    private static Preview? active;

    internal static RunSeats? Pair(StartRunLobby lobby) => active?.Pair(lobby);

    internal static bool CanReady(StartRunLobby lobby)
    {
        if (active?.AwaitingConsent(lobby) != true) return true;
        active.Show();
        return false;
    }

    internal static RunSeats? Capture(StartRunLobby lobby, List<Player> players) =>
        active?.Capture(lobby, players);

    [HarmonyPostfix, HarmonyPatch(nameof(NCharacterSelectScreen.OnSubmenuOpened))]
    private static void Open(NCharacterSelectScreen __instance)
    {
        Close();
        try
        {
            var lobby = __instance.Lobby;
            if (lobby?.NetService.Type is NetGameType.Host or NetGameType.Client)
            {
                var id = MessageTypes.TypeToId<DraftMessage>();
                var duel = MessageTypes.TypeToId<DuelMessage>();
                if (!MessageTypes.TryGetMessageType(duel, out var wire) || wire != typeof(DuelMessage))
                    throw new InvalidOperationException("Duel message is not registered.");
                if (!MessageTypes.TryGetMessageType(id, out var type) || type != typeof(DraftMessage))
                    throw new InvalidOperationException("Lobby message is not registered.");
                active = new Preview(__instance, new LobbyLink(lobby));
            }
            else if (lobby?.NetService.Type is null or NetGameType.Singleplayer)
                active = new Preview(__instance, null);
        }
        catch (Exception ex)
        {
            Log.Error($"[WillOfTheSpire] Lobby preview unavailable: {ex.Message}");
        }
    }

    [HarmonyPostfix, HarmonyPatch(nameof(NCharacterSelectScreen._Input))]
    private static void Input(NCharacterSelectScreen __instance, InputEvent __0)
    {
        if (__0 is InputEventKey { Pressed: true, Echo: false } &&
            __0.IsActionPressed(MegaCrit.Sts2.Core.ControllerInput.MegaInput.viewMap) &&
            __instance.IsVisibleInTree() && DuelHooks.Console is { Visible: false } hidden && hidden.ToggleMap())
        {
            __instance.GetViewport().SetInputAsHandled();
            return;
        }
        if (__0 is InputEventKey { Keycode: Key.F8, Pressed: true, Echo: false }
            && __instance.IsVisibleInTree() && active?.Screen == __instance)
        {
            if (DuelHooks.Console is { } console) console.ToggleBook();
            else active.Show();
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(NCharacterSelectScreen.OnSubmenuClosed))]
    private static void Close()
    {
        DuelHooks.LeaveSelection();
        active?.Dispose();
        active = null;
    }
}
