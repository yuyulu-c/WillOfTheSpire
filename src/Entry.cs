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

namespace WillOfTheSpire;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    public static void Initialize()
    {
        var harmony = new Harmony("WillOfTheSpire");
        harmony.CreateClassProcessor(typeof(SelectHooks)).Patch();
        harmony.CreateClassProcessor(typeof(RunHooks)).Patch();
        Log.Info($"[WillOfTheSpire] 0.2.0 / {ModHelper.GetGameVersion()} / F8: lobby preview");
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen))]
internal static class SelectHooks
{
    private static Preview? active;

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
        if (__0 is InputEventKey { Keycode: Key.F8, Pressed: true, Echo: false }
            && __instance.IsVisibleInTree() && active?.Screen == __instance)
            active.Show();
    }

    [HarmonyPrefix, HarmonyPatch(nameof(NCharacterSelectScreen.OnSubmenuClosed))]
    private static void Close()
    {
        active?.Dispose();
        active = null;
    }
}
