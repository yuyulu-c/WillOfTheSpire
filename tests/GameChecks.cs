using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using WillOfTheSpire;
using WillOfTheSpire.Lobby;
using WillOfTheSpire.Duel;

internal static class GameChecks
{
    public static void Manifest()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "WillOfTheSpire.json"));
        var manifest = ModManifest.ReadFromStream(input, out var errors);
        var entry = typeof(Entry);
        var attr = entry.GetCustomAttribute<ModInitializerAttribute>();
        var build = entry.Assembly.GetName().Version!;
        if (DraftMessage.Build != (uint)((build.Major << 16) | (build.Minor << 8) | build.Build))
            throw new Exception("Update the lobby version");
        if (manifest is null || errors is { Count: > 0 } || !manifest.hasDll || manifest.hasPck ||
            !manifest.affectsGameplay || manifest.id != entry.Assembly.GetName().Name ||
            manifest.version != entry.Assembly.GetName().Version!.ToString(3) ||
            attr is null || entry.GetMethod(attr.initializerMethod) is not { IsStatic: true })
            throw new Exception("Manifest or initializer mismatch");
    }

    public static DraftMessage RoundTrip(DraftMessage value)
    {
        var writer = new PacketWriter();
        value.Serialize(writer);
        var reader = new PacketReader();
        reader.Reset(writer.Buffer);
        var result = new DraftMessage();
        result.Deserialize(reader);
        if (reader.BitPosition != writer.BitPosition || value.Winner != result.Winner ||
            !(value.Seats ?? []).SequenceEqual(result.Seats ?? []))
            throw new Exception("Packet mismatch");
        return result;
    }

    public static DuelMessage RoundTrip(DuelMessage value)
    {
        var writer = new PacketWriter();
        value.Serialize(writer);
        var reader = new PacketReader();
        reader.Reset(writer.Buffer);
        var result = new DuelMessage();
        result.Deserialize(reader);
        if (reader.BitPosition != writer.BitPosition || value.Step != result.Step ||
            value.Kind != result.Kind || value.Slot != result.Slot || value.Target != result.Target ||
            value.Form != result.Form || value.Pressure != result.Pressure ||
            value.Attacks != result.Attacks || value.Skills != result.Skills || value.Playable != result.Playable ||
            value.Round != result.Round || value.Seconds != result.Seconds || value.Energy != result.Energy ||
            !(value.Enemies ?? []).SequenceEqual(result.Enemies ?? []) ||
            !(value.Hand ?? []).SequenceEqual(result.Hand ?? []))
            throw new Exception("Duel packet mismatch");
        return result;
    }

    public static void Hooks()
    {
        var harmony = new Harmony("WillOfTheSpire.OfflineChecks");
        harmony.CreateClassProcessor(typeof(SelectHooks)).Patch();
        harmony.CreateClassProcessor(typeof(RunHooks)).Patch();
        var runHooks = harmony.GetPatchedMethods()
            .Where(m => m.DeclaringType != typeof(NCharacterSelectScreen)).Select(m => m.Name).ToHashSet();
        if (!runHooks.SetEquals(["GeneratePlayers", "SetUpNewSingleplayer", "SetUpNewMultiplayer", "AfterSideTurnStart"]))
            throw new Exception("Unexpected run hooks");
        var names = harmony.GetPatchedMethods().Where(m => m.DeclaringType == typeof(NCharacterSelectScreen))
            .Select(m => m.Name).ToHashSet();
        if (!names.SetEquals(["OnSubmenuOpened","_Input","OnSubmenuClosed"]))
            throw new Exception("Unexpected hooks");
        harmony.CreateClassProcessor(typeof(DuelHooks)).Patch();
        var targets = harmony.GetPatchedMethods().Select(m => m.DeclaringType?.Name + "." + m.Name).ToHashSet();
        if (!targets.IsSupersetOf(["NCharacterSelectScreen.BeginRun", "NGame.StartNewMultiplayerRun",
            "NRun._Process", "StartRunLobby.CleanUp", "RunManager.CleanUp"]))
            throw new Exception("Missing duel hooks");
    }
}
