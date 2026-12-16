using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Audio.Debug;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Use the game's packed scenes, but not their player binding, capstone stack
// or combat pause. The grid, scrollbar, holders and buttons run normally.
[HarmonyPatch]
internal static class DetachedScreens
{
    private static readonly ConditionalWeakTable<Control, object> Owned = new();

    public static Control Create(bool deck)
    {
        var paths = deck ? NDeckViewScreen.AssetPaths : NCardPileScreen.AssetPaths;
        var screen = PreloadManager.Cache.GetScene(paths.First()).Instantiate<Control>();
        return Mark(screen);
    }

    public static T Mark<T>(T screen) where T : Control
    {
        Owned.Add(screen, new object());
        return screen;
    }

    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> Lifecycle()
    {
        foreach (var type in new[] { typeof(NCardPileScreen), typeof(NDeckViewScreen), typeof(NEnergyCounter) })
            foreach (var name in new[] { "_EnterTree", "_Ready", "_ExitTree" })
                yield return AccessTools.DeclaredMethod(type, name);
    }

    [HarmonyPrefix]
    private static bool BindPlayer(Control __instance) => !Owned.TryGetValue(__instance, out _);
}

internal sealed class NativePileView(DuelMessage frame, WillPile pile, bool zh,
    Action back, Action<WillPile> switchPile, Action<int> choose, CarrySelection? carry = null)
{
    private readonly Control host = new() { ZIndex = 60, MouseFilter = Control.MouseFilterEnum.Stop };
    private readonly Dictionary<CardModel, PileEntry> slots = new(ReferenceEqualityComparer.Instance);
    private readonly List<CardModel> models = [];
    private NCardGrid grid = null!;
    private readonly WillInspection inspector = new();
    private RichTextLabel bottom = null!;
    private bool closed, upgraded, descending, bound;
    private int seconds;
    private readonly List<(string Key, Action Callback)> shortcuts = [];
    private DeckOrder order;
    public WillPile Pile => pile;
    private bool Deck => pile is WillPile.Deck or WillPile.Forge or WillPile.Carry;
    public bool Inspecting => inspector.Active;
    private static string Ui(string key) => new LocString("gameplay_ui", key).GetFormattedText();

    public void Mount(Control parent)
    {
        parent.AddChild(host);
        host.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        host.TreeExiting += Unbind;
        if (Deck)
        {
            var shade = new ColorRect();
            host.AddChild(shade);
            shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            FadeIn(shade);
        }
        var screen = DetachedScreens.Create(Deck);
        host.AddChild(screen);
        screen.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        screen.ProcessMode = Node.ProcessModeEnum.Inherit;
        screen.Show();
        grid = screen.GetNode<NCardGrid>("CardGrid");
        var button = screen.GetNode<NButton>("BackButton");
        if (carry is not null)
        {
            button.Disable();
            button.Hide();
            NativeChoices.Button(screen, zh ? "确认继承" : "Confirm", screen.Size * new Vector2(.865f, .91f),
                screen.Size.X * .21f, MegaInput.endTurn, () =>
                {
                    if (!closed && !Inspecting && seconds > 0) carry.Lock();
                });
        }
        else
        {
            button.Released += _ => Return();
            button.Enable();
        }
        grid.HolderPressed += Press;
        grid.HolderAltPressed += Inspect;
        grid.InsetForTopBar();
        grid.SetCanScroll(true);
        if (Deck) BindSorters(screen);
        else FadeIn(screen.GetNode<ColorRect>("Background"));
        bottom = screen.GetNode<RichTextLabel>("%BottomLabel");
        bottom.BbcodeEnabled = true;
        bottom.MouseFilter = Control.MouseFilterEnum.Ignore;
        if (frame.Kind == DuelKind.Library)
        {
            bottom.GrowVertical = Control.GrowDirection.Begin;
            bottom.FitContent = true;
        }
        bottom.Text = "[center]" + Footer() + "[/center]";
        bottom.Show();
        Refresh();
        NDebugAudioManager.Instance?.Play("map_open.mp3");
        if (NHotkeyManager.Instance is not { } keys) return;
        keys.AddBlockingScreen(host);
        bound = true;
        if (carry is not null) return;
        keys.PushHotkeyPressedBinding(MegaInput.cancel, host, Return);
        keys.PushHotkeyPressedBinding(MegaInput.pauseAndBack, host, Return);
        void Shortcut(string key, WillPile target)
        {
            void Switch()
            {
                if (closed || Inspecting) return;
                if (frame.Kind == DuelKind.Turn) switchPile(target);
                else Return();
            }
            keys.PushHotkeyReleasedBinding(key, host, Switch);
            shortcuts.Add((key, Switch));
        }
        if (frame.Kind == DuelKind.Turn)
        {
            Shortcut(MegaInput.viewDrawPile, WillPile.Draw);
            Shortcut(MegaInput.viewDiscardPile, WillPile.Discard);
            Shortcut(MegaInput.viewExhaustPileAndTabRight, WillPile.Exhaust);
        }
        Shortcut(MegaInput.viewDeckAndTabLeft, WillPile.Deck);
    }

    private static void FadeIn(ColorRect shade)
    {
        shade.Show();
        shade.Color = Colors.White;
        shade.Modulate = StsColors.transparentBlack;
        shade.CreateTween().TweenProperty(shade, "modulate", StsColors.screenBackdrop, .15);
    }

    public void Clock(int left)
    {
        seconds = left;
        if (carry is not null && !closed) bottom.Text = "[center]" + Footer() + "[/center]";
    }

    private string Footer()
    {
        if (carry is not null)
            return $"{(zh ? "跨章继承" : "Carry over")}    {carry.Count}/{frame.Limit}    {seconds}s";
        if (pile == WillPile.Forge) return zh ? "锻造：选择一张未升级的牌。" : "Forge: choose an unupgraded card.";
        var info = Ui(pile switch
        {
            WillPile.Draw => "DRAW_PILE_INFO",
            WillPile.Discard => "DISCARD_PILE_INFO",
            WillPile.Exhaust => "EXHAUST_PILE_INFO",
            _ => "DECK_PILE_INFO"
        });
        if (frame.Kind != DuelKind.Library) return info;
        var owned = (frame.Relics ?? []).GroupBy(x => x).Select(g => (g.Key switch
        {
            WillRelic.Quill => zh ? "羽笔" : "Quill",
            WillRelic.Ember => zh ? "余烬" : "Ember",
            _ => zh ? "沙漏" : "Hourglass"
        }) + " ×" + g.Count());
        var belt = (frame.Belt ?? []).Select(b => WillCards.Potion(b, zh));
        var inventory = new[] { (zh ? "金币 " : "Gold ") + frame.Gold }.Concat(owned).Concat(belt);
        return info + "\n[color=#ffd167]" + string.Join("    ", inventory) + "[/color]";
    }

    private void BindSorters(Control screen)
    {
        grid.YOffset = 100;
        var material = ModelDb.Card<StrikeIronclad>().Pool.FrameMaterial as ShaderMaterial;
        if (material is not null) screen.GetNode<Control>("%SortingBg").Material = material;
        void Connect(string path, string label, DeckOrder sort)
        {
            var button = screen.GetNode<NCardViewSortButton>(path);
            button.SetLabel(Ui(label));
            if (material is not null) button.SetHue(material);
            button.Released += _ =>
            {
                if (closed) return;
                order = sort;
                descending = button.IsDescending;
                Refresh();
            };
            button.Enable();
        }
        Connect("%ObtainedSorter", "SORT_OBTAINED", DeckOrder.Obtained);
        Connect("%CardTypeSorter", "SORT_TYPE", DeckOrder.Type);
        Connect("%CostSorter", "SORT_COST", DeckOrder.Cost);
        Connect("%AlphabeticalSorter", "SORT_ALPHABET", DeckOrder.Name);
        screen.GetNode<MegaLabel>("%ViewUpgradesLabel").SetTextAutoSize(Ui("VIEW_UPGRADES"));
        var upgrades = screen.GetNode<NTickbox>("%Upgrades");
        upgrades.IsTicked = upgraded = pile == WillPile.Forge;
        upgrades.Toggled += box =>
        {
            if (closed) return;
            upgraded = box.IsTicked;
            Refresh();
        };
        upgrades.Enable();
    }

    private void Refresh()
    {
        if (carry is not null)
            foreach (var (old, entry) in slots)
                if (carry.Selected(entry.Slot)) grid.UnhighlightCard(old);
        slots.Clear();
        models.Clear();
        foreach (var entry in PileEntry.List(frame, pile, order, descending, zh, upgraded))
        {
            var model = WillCards.Model(upgraded ? entry.Card.Plus() : entry.Card, frame.Form, zh);
            slots.Add(model, entry);
            models.Add(model);
        }
        // Native type/cost sorting would compare the temporary templates instead.
        if (models.Count != 0) grid.SetCards(models, PileType.None, [SortingOrders.Ascending]);
        else grid.ClearGrid();
        if (carry is not null)
            foreach (var (model, entry) in slots)
                if (carry.Selected(entry.Slot)) grid.HighlightCard(model);
    }

    private void Press(NCardHolder holder)
    {
        if (closed || Inspecting || holder.CardModel is not { } model || !slots.TryGetValue(model, out var entry)) return;
        if (carry is not null)
        {
            if (seconds <= 0 || !carry.Toggle(entry.Slot)) return;
            if (carry.Selected(entry.Slot)) grid.HighlightCard(model);
            else grid.UnhighlightCard(model);
            Clock(seconds);
        }
        else if (pile == WillPile.Forge) choose(entry.Slot);
        else Inspect(holder);
    }

    private void Inspect(NCardHolder holder)
    {
        if (closed || Inspecting) return;
        int index = models.FindIndex(m => ReferenceEquals(m, holder.CardModel));
        if (index < 0) return;
        var cards = upgraded
            ? models.Select(m => WillCards.Model(slots[m].Card, frame.Form, zh)).ToList()
            : models.ToList();
        inspector.Open(cards, index, upgraded);
    }

    private void Return()
    {
        if (!closed && !Inspecting) back();
    }

    private void Unbind()
    {
        inspector.Close();
        if (!bound) return;
        bound = false;
        if (NHotkeyManager.Instance is not { } keys) return;
        if (carry is null)
        {
            keys.RemoveHotkeyPressedBinding(MegaInput.cancel, host, Return);
            keys.RemoveHotkeyPressedBinding(MegaInput.pauseAndBack, host, Return);
        }
        foreach (var (key, callback) in shortcuts)
            keys.RemoveHotkeyReleasedBinding(key, host, callback);
        shortcuts.Clear();
        keys.RemoveBlockingScreen(host);
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        Unbind();
        if (!GodotObject.IsInstanceValid(host)) return;
        host.Hide();
        host.QueueFree();
    }
}
