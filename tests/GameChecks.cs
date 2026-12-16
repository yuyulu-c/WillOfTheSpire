using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.addons.mega_text;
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
            (value.Version >= 0x000300 && value.Consents != result.Consents) ||
            value.TrainingOnly != result.TrainingOnly || value.Volunteer != result.Volunteer ||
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
        if (reader.BitPosition != writer.BitPosition || value.Step != result.Step || value.Session != result.Session ||
            value.Climber != result.Climber || value.Treasure != result.Treasure || value.Limit != result.Limit ||
            !(value.Options ?? []).SequenceEqual(result.Options ?? []) ||
            !(value.Indices ?? []).SequenceEqual(result.Indices ?? []) ||
            value.Kind != result.Kind || value.Slot != result.Slot || value.Target != result.Target ||
            value.KeepOptions != result.KeepOptions || value.Retained != result.Retained ||
            value.Payment != result.Payment || value.Extra != result.Extra || value.Discount != result.Discount ||
            value.Legacies != result.Legacies || value.Bottle != result.Bottle ||
            !(value.Belt ?? []).SequenceEqual(result.Belt ?? []) ||
            !(value.Relics ?? []).SequenceEqual(result.Relics ?? []) ||
            value.Form != result.Form || value.Pressure != result.Pressure ||
            value.Attacks != result.Attacks || value.Skills != result.Skills || value.Playable != result.Playable ||
            value.Round != result.Round || value.Seconds != result.Seconds || value.Energy != result.Energy ||
            value.Shuffled != result.Shuffled || value.Gold != result.Gold || value.Paused != result.Paused ||
            value.Gain != result.Gain || value.Relic != result.Relic ||
            value.Visit != result.Visit || value.Sold != result.Sold ||
            !(value.Deck ?? []).SequenceEqual(result.Deck ?? []) ||
            !(value.Draw ?? []).SequenceEqual(result.Draw ?? []) ||
            !(value.Discard ?? []).SequenceEqual(result.Discard ?? []) ||
            !(value.Exhaust ?? []).SequenceEqual(result.Exhaust ?? []) ||
            !(value.Enemies ?? []).SequenceEqual(result.Enemies ?? []) ||
            !(value.Hand ?? []).SequenceEqual(result.Hand ?? []))
            throw new Exception("Duel packet mismatch");
        return result;
    }

    public static void Visuals()
    {
        void Field<T, U>(string name)
        {
            if (AccessTools.Field(typeof(T), name)?.FieldType != typeof(U))
                throw new Exception($"Missing {typeof(T).Name}.{name}");
        }
        Field<NIntent, MegaRichTextLabel>("_valueLabel");
        Field<NIntent, MegaCrit.Sts2.Core.MonsterMoves.Intents.AbstractIntent>("_intent");
        Field<NCard, MegaLabel>("_titleLabel");
        Field<NCard, MegaLabel>("_energyLabel");
        Field<NCard, MegaRichTextLabel>("_descriptionLabel");
        Field<NCombatCardPile, MegaLabel>("_countLabel");
        Field<NCombatCardPile, Godot.Control>("_icon");
        Field<NCombatUi, NCombatPilesContainer>("_combatPilesContainer");
        Field<NTopBarDeckButton, MegaLabel>("_countLabel");
        Field<NHandCardHolder, MegaLabel>("_handIndexLabel");
        Field<NCardGrid, Godot.Control>("_scrollContainer");
        Field<NCardGrid, NScrollbar>("_scrollbar");
        Field<NCardPileScreen, NCardGrid>("_grid");
        Field<NDeckViewScreen, NCardGrid>("_grid");
        Field<NInspectCardScreen, List<CardModel>>("_cards");
        Field<NInspectCardScreen, int>("_index");
        Field<NInspectCardScreen, NCard>("_card");
        Field<NInspectCardScreen, NTickbox>("_upgradeTickbox");
        Field<NCardRewardSelectionScreen, IReadOnlyList<CardCreationResult>>("_options");
        Field<NCardRewardSelectionScreen, IReadOnlyList<CardRewardAlternative>>("_extraOptions");
        Field<NCardRewardSelectionScreen, Godot.Control>("_cardRow");
        Field<NCardRewardSelectionScreen, TaskCompletionSource<int?>>("_completionSource");
        // Detect renamed paths and translation keys without loading a Godot scene.
        void Contract<T>(string method, params string[] names)
        {
            var code = PatchProcessor.GetOriginalInstructions(AccessTools.DeclaredMethod(typeof(T), method));
            var found = code.Select(i => i.operand).OfType<string>().ToHashSet();
            foreach (var name in names)
                if (!found.Contains(name)) throw new Exception($"{typeof(T).Name}.{method} missing {name}");
        }
        Contract<NCardRewardSelectionScreen>("_Ready", "UI/Banner", "UI/RewardAlternatives", "UI/CardRow");
        Contract<NCardRewardAlternativeButton>("_Ready", "Label");
        Contract<NRestSiteButton>("_Ready", "%Label", "%Icon");
        Contract<NMerchantRoom>("_Ready", "%Inventory");
        Contract<NMerchantInventory>("_Ready", "%CharacterCards");
        Contract<NMerchantSlot>("ConnectSignals", "%CostLabel");
        Contract<NPlayerTurnBanner>("_Ready", "Label");
        Contract<NEnergyCounter>("_Ready", "Label");
        Contract<NDrawPileButton>("_Ready", "OPEN_EMPTY_DRAW");
        Contract<NDiscardPileButton>("_Ready", "OPEN_EMPTY_DISCARD");
        Contract<NCombatPilesContainer>("_Ready", "%DrawPile", "%DiscardPile", "%ExhaustPile");
        Contract<NCardPileScreen>("_Ready", "CardGrid", "BackButton", "%BottomLabel", "Background",
            "DRAW_PILE_INFO", "DISCARD_PILE_INFO", "EXHAUST_PILE_INFO");
        Contract<NCardsViewScreen>("ConnectSignals", "CardGrid", "BackButton", "%BottomLabel", "%Upgrades");
        Contract<NDeckViewScreen>("_Ready", "%SortingBg", "%ObtainedSorter", "%CardTypeSorter", "%CostSorter",
            "%AlphabeticalSorter", "%ViewUpgradesLabel", "DECK_PILE_INFO", "SORT_OBTAINED", "SORT_TYPE",
            "SORT_COST", "SORT_ALPHABET", "VIEW_UPGRADES");
        Field<NCombatUi, NEnergyCounter>("_energyCounter");
        Field<NEnergyCounter, MegaLabel>("_label");
        Field<NEndTurnButton, MegaLabel>("_label");
        Field<NTargetManager, NTargetingArrow>("_targetingArrow");
        for (int count = 1; count <= 10; ++count)
        {
            float previous = float.MinValue;
            for (int i = 0; i < count; ++i)
            {
                var position = HandPosHelper.GetPosition(count, i);
                if (position.X <= previous || !float.IsFinite(HandPosHelper.GetAngle(count, i)) ||
                    HandPosHelper.GetScale(count).X <= 0)
                    throw new Exception("Incompatible hand layout");
                previous = position.X;
                foreach (var screen in new Godot.Vector2[] { new(1280, 720), new(1920, 1080), new(2560, 1080), new(1024, 768) })
                {
                    var (center, scale, angle) = HandMotion.Pose(screen, count, i, i);
                    var half = scale * new Godot.Vector2(145, 205);
                    if (center.X - half.X < 0 || center.Y - half.Y < 0 ||
                        center.X + half.X > screen.X || center.Y + half.Y > screen.Y || angle != 0)
                        throw new Exception("Focused card clipped");
                    var rest = HandMotion.Pose(screen, count, i);
                    if (HandMotion.RestSlot(screen, count, rest.Center) != i ||
                        HandMotion.RestSlot(screen, count, new(rest.Center.X, screen.Y - 1)) != i)
                        throw new Exception($"Hand slot lost while lifting {screen} / {count} / {i}");
                    if (rest.Center.Y <= center.Y || rest.Center.Y >= screen.Y)
                        throw new Exception("Hand not within reach");
                }
            }
        }
    }

    public static void Hooks()
    {
        var harmony = new Harmony("WillOfTheSpire.OfflineChecks");
        harmony.CreateClassProcessor(typeof(SelectHooks)).Patch();
        harmony.CreateClassProcessor(typeof(RunHooks)).Patch();
        var runHooks = harmony.GetPatchedMethods()
            .Where(m => m.DeclaringType != typeof(NCharacterSelectScreen)).Select(m => m.Name).ToHashSet();
        if (!runHooks.SetEquals(["GeneratePlayers", "SetUpNewSingleplayer", "SetUpNewMultiplayer",
            "AfterSideTurnStart", "AfterCombatVictory", "AfterDeath", "AfterActEntered", "TravelToMapCoord", "_Input", "Close"]))
            throw new Exception("Unexpected run hooks");
        var names = harmony.GetPatchedMethods().Where(m => m.DeclaringType == typeof(NCharacterSelectScreen))
            .Select(m => m.Name).ToHashSet();
        if (!names.SetEquals(["OnSubmenuOpened","_Input","OnSubmenuClosed"]))
            throw new Exception("Unexpected hooks");
        harmony.CreateClassProcessor(typeof(DuelHooks)).Patch();
        harmony.CreateClassProcessor(typeof(ExpeditionBattle)).Patch();
        harmony.CreateClassProcessor(typeof(ChestHooks)).Patch();
        harmony.CreateClassProcessor(typeof(WillCards)).Patch();
        harmony.CreateClassProcessor(typeof(WillGrid)).Patch();
        harmony.CreateClassProcessor(typeof(DetachedScreens)).Patch();
        harmony.CreateClassProcessor(typeof(CheckpointHooks)).Patch();
        var targets = harmony.GetPatchedMethods().Select(m => m.DeclaringType?.Name + "." + m.Name).ToHashSet();
        if (!targets.IsSupersetOf(["SaveManager.SaveRun", "SaveManager.IncrementNumReloads",
            "RunManager.InitializeShared", "NGame.StartNewSingleplayerRun", "RunManager.OnEnded"]))
            throw new Exception("Missing checkpoint hooks");
        if (!targets.IsSupersetOf(["NCardRewardSelectionScreen.InspectCard", "NCardRewardSelectionScreen.SelectCard",
            "NCardRewardSelectionScreen.OnAlternateRewardSelected", "NRestSiteButton.OnRelease",
            "NRestSiteButton.RefreshTextState", "PileTypeExtensions.GetTargetPosition",
            "NEnergyCounter._Ready", "NEnergyCounter._EnterTree", "NEnergyCounter._ExitTree"]))
            throw new Exception("Missing decision or remote HUD hooks");
        if (!targets.IsSupersetOf(["NCard.UpdateVisuals", "NCard.UpdatePortrait", "NCardHolder.CreateHoverTips", "NHandCardHolder.UpdateCard",
            "NInspectCardScreen.UpdateCardDisplay", "NCardPileScreen._Ready", "NDeckViewScreen._Ready",
            "NCardPileScreen._EnterTree", "NCardPileScreen._ExitTree", "NDeckViewScreen._EnterTree", "NDeckViewScreen._ExitTree"]))
            throw new Exception("Missing Will UI hooks");
        if (!targets.IsSupersetOf(["NTreasureRoomRelicCollection.InitializeRelics", "NTreasureRoomRelicCollection.OnRelicsAwarded",
            "TreasureRoomRelicSynchronizer.PickRelicLocally", "TreasureRoomRelicSynchronizer.OnRoomExited",
            "CreatureCmd.ApplyDamageResults"])) throw new Exception("Missing relic or damage hooks");
        if (!targets.IsSupersetOf(["PreloadManager.GetCombatAssetPaths", "Hook.ModifyDamage",
            "Hook.AfterDamageReceived", "Hook.AfterSideTurnEnd", "Hook.AfterAttack"]))
            throw new Exception("Missing expedition hooks");
        if (!targets.IsSupersetOf(["NCharacterSelectScreen.BeginRun", "NGame.StartNewMultiplayerRun",
            "NRun._Process", "StartRunLobby.CleanUp", "StartRunLobby.SetReady", "RunManager.CleanUp"]))
            throw new Exception("Missing duel hooks");
    }
}
