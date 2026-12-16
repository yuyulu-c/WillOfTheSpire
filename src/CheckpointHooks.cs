using System.Runtime.CompilerServices;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire;

[HarmonyPatch]
internal static class CheckpointHooks
{
    private static readonly ConditionalWeakTable<RunState, CheckpointFile> Slots = new();
    private static readonly ConditionalWeakTable<SerializableRun, object> Loading = new();
    private static readonly ConditionalWeakTable<RunState, object> Failed = new();

    private static CheckpointFile Open(RunSeats seats)
    {
        var manager = SaveManager.Instance;
        if (!manager.IsProfileInitialized) throw new InvalidOperationException("No active profile.");
        return new(ProjectSettings.GlobalizePath("user://WillOfTheSpire/checkpoints"),
            manager.GetProfileScopedPath("WillOfTheSpire"), ModHelper.GetGameVersion() ??
                throw new InvalidOperationException("Unknown game build."), seats);
    }

    internal static string? Summary(RunSeats seats)
    {
        try
        {
            var data = Open(seats).Read();
            WillRun.Restore(data.Will);
            var local = DateTimeOffset.FromUnixTimeSeconds(data.SavedAt).ToLocalTime();
            return $"{data.Act + 1} / {data.Floor}   {local:MM-dd HH:mm}";
        }
        catch (Exception) { return null; }
    }

    internal static void Start(RunState state, RunSeats seats)
    {
        if (seats.Checkpoint != CheckpointMode.New) return;
        try { Slots.Add(state, Open(seats)); }
        catch (Exception ex)
        {
            Failed.Add(state, new object());
            Warn("unavailable", ex);
        }
    }

    private static void Warn(string reason, Exception error) =>
        Log.Warn($"[WillOfTheSpire] Checkpoint {reason}: {error.GetType().Name}");

    private static void Notice(bool saved)
    {
        try { ShowNotice(saved); }
        catch (Exception ex) { Warn("notification unavailable", ex); }
    }

    private static void ShowNotice(bool saved)
    {
        if (NRun.Instance is not { } parent || !parent.IsInsideTree()) return;
        bool zh = LocManager.Instance.Language is "zhs" or "zht";
        var label = WillHud.Caption(parent, 23, true);
        label.Text = saved ? (zh ? "意志试战 · 已保存检查点" : "Duel checkpoint saved")
            : (zh ? "意志试战 · 检查点保存失败" : "Duel checkpoint not saved");
        label.TopLevel = true;
        label.ZIndex = 140;
        var size = parent.GetViewportRect().Size;
        label.Size = new(size.X, 48);
        label.Position = new(0, size.Y * .13f);
        var tween = label.CreateTween();
        tween.TweenInterval(saved ? 2 : 4);
        tween.TweenProperty(label, "modulate:a", 0, .25);
        tween.TweenCallback(Callable.From(label.QueueFree));
    }

    // The game requests a save before generating a room, and after a completed
    // combat/event. Capture both sides on the same thread, before the next choice.
    [HarmonyPrefix, HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveRun))]
    private static void Capture(AbstractRoom? preFinishedRoom)
    {
        var manager = RunManager.Instance;
        if (manager?.DebugOnlyGetState() is not { } state) return;
        if (Failed.Remove(state)) Notice(false);
        if (!Slots.TryGetValue(state, out var file) ||
            manager.ShouldSave || manager.IsCleaningUp || manager.HasRunEnded || state.CurrentMapCoord is null ||
            RunHooks.ForCheckpoint(state) is not { RegionPlayed: { } region } progress) return;
        try
        {
            if (AvatarKit.RegionOf(state.Act) != region) return;
            var save = manager.ToSave(preFinishedRoom);
            Validate(save, state.CurrentActIndex, state.VisitedMapCoords.Count);
            var world = JsonSerializer.SerializeToUtf8Bytes(save, JsonSerializationUtility.GetTypeInfo(save));
            file.Save(progress, world, state.CurrentActIndex, state.VisitedMapCoords.Count);
            Notice(true);
        }
        catch (Exception ex)
        {
            Warn("write failed; last valid room retained", ex);
            Notice(false);
        }
    }

    internal static void Validate(SerializableRun save, int act, int floor)
    {
        if (save.GameMode != GameMode.Standard || save.IsCustomGame || save.DailyTime is not null ||
            save.Players is not { Count: 1 } || save.Players[0].NetId != NetSingleplayerGameService.defaultNetId ||
            save.CurrentActIndex != act || save.Acts is not { Count: 3 } ||
            save.VisitedMapCoords?.Count != floor || floor < 1 || act is < 0 or > 2)
            throw new InvalidDataException("Not a single simulation at this boundary.");
    }

    // Keep the vanilla character-select transition and its exception handling.
    [HarmonyPrefix, HarmonyPatch(typeof(NGame), nameof(NGame.StartNewSingleplayerRun))]
    private static bool Continue(NGame __instance, Player player, GameMode gameMode, bool isCustomGame,
        ref Task<RunState> __result)
    {
        var duel = DuelHooks.Launching(player);
        var seats = duel?.Seats ?? RunHooks.Starting(player);
        if (seats is not { Checkpoint: CheckpointMode.Resume }) return true;
        if (gameMode != GameMode.Standard || isCustomGame)
            throw new InvalidOperationException("Cannot resume into a custom game.");
        __result = Load(__instance, seats, duel);
        return false;
    }

    private static async Task<RunState> Load(NGame game, RunSeats seats, DuelSession? duel)
    {
        var file = Open(seats);
        var data = file.Read();
        var progress = WillRun.Restore(data.Will);
        var save = JsonSerializer.Deserialize(data.World, JsonSerializationUtility.GetTypeInfo<SerializableRun>())
            ?? throw new InvalidDataException("Missing saved world.");
        Validate(save, data.Act, data.Floor);
        if (save.SchemaVersion != SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>())
            throw new InvalidDataException("Game save schema changed.");
        var state = RunState.FromSerializable(save);
        var region = AvatarKit.RegionOf(state.Act);
        Avatar[] bosses = state.Act.HasSecondBoss
            ? [AvatarKit.Boss(state.Act.BossEncounter), AvatarKit.Boss(state.Act.SecondBossEncounter)]
            : [AvatarKit.Boss(state.Act.BossEncounter)];
        if (region != data.Will.Region || !Chapter.Candidates(region, bosses).Contains(data.Will.Avatar))
            throw new InvalidDataException("Chapter or boss mismatch.");

        var manager = RunManager.Instance;
        var originalSeats = data.Owner.Restore();
        Slots.Add(state, file);
        Loading.Add(save, new object());
        try
        {
            await manager.SetUpSavedSingleplayer(state, save);
            if (manager.ShouldSave || !ReferenceEquals(state, manager.DebugOnlyGetState()))
                throw new InvalidOperationException("Cannot isolate the restored simulation.");
            RunHooks.Restore(state, originalSeats, progress, duel);
            game.ReactionContainer.InitializeNetworking(manager.NetService);
            await game.LoadRun(state, save.PreFinishedRoom);
            await game.Transition.FadeIn(.8f);
            await RunHooks.VisitAfterTravel(Task.CompletedTask, state, duel is null ? originalSeats : null, duel);
            return state;
        }
        catch
        {
            Slots.Remove(state);
            if (ReferenceEquals(state, manager.DebugOnlyGetState())) manager.CleanUp(true);
            throw;
        }
        finally { Loading.Remove(save); }
    }

    // SetUpSavedSingleplayer normally writes current_run on reload, even before
    // InitializeShared sets ShouldSave. Suppress that write only for our own object.
    [HarmonyPrefix, HarmonyPatch(typeof(SaveManager), nameof(SaveManager.IncrementNumReloads))]
    private static bool IsolateReload(SerializableRun save, ref Task __result)
    {
        if (!Loading.TryGetValue(save, out _)) return true;
        save.NumReloads++;
        __result = Task.CompletedTask;
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), "InitializeShared")]
    private static void IsolateRun(RunManager __instance, ref bool shouldSave)
    {
        if (__instance.DebugOnlyGetState() is { } state && Slots.TryGetValue(state, out _))
            shouldSave = false;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), nameof(RunManager.OnEnded))]
    private static void End(RunManager __instance)
    {
        if (__instance.DebugOnlyGetState() is not { } state || !Slots.TryGetValue(state, out var file)) return;
        Slots.Remove(state);
        try { file.Finish(); }
        catch (Exception ex) { Warn("could not mark run finished", ex); }
    }
}
