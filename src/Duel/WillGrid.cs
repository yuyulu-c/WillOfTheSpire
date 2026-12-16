using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Do not push to the player's overlay stack: it owns the climber's rewards.
// The native screen emits only an index; the actual purchase stays on the host.
[HarmonyPatch]
internal sealed class WillGrid(Control parent, bool zh, Action<WillPile> browse, Action<int> submit)
{
    private static readonly ConditionalWeakTable<NCardRewardSelectionScreen, NativeChoices> Rewards = new();
    private NativeChoices? ui;
    private DuelMessage frame;
    private Label? timer;
    private int seconds;
    private readonly Dictionary<int, Vector2> origins = [];
    private bool planning, sent;
    public bool Open => ui?.Alive == true;
    public bool Inspecting => ui?.Inspector.Active == true;
    private string T(string cn, string en) => zh ? cn : en;
    private bool Available(int slot) => (frame.Playable & (1 << slot)) != 0;

    public void Show(DuelMessage view, int left)
    {
        frame = view;
        sent = planning = false;
        Resize(left);
    }

    public void Clock(int left)
    {
        seconds = left;
        if (timer is not null) timer.Text = $"{left}s";
    }

    public void Resize(int left)
    {
        Hide();
        origins.Clear();
        var page = ui = new NativeChoices(parent);
        var size = page.Size;
        if (frame.Visit == Visit.Merchant) Shop(page);
        else if (frame.Visit == Visit.Rest && !planning) Camp(page);
        else RewardsScreen(page);
        timer = WillHud.Caption(page.Root, 27, true);
        timer.Position = new(size.X - 132, 25);
        timer.Size = new(120, 60);
        Clock(left);
        NativeChoices.Button(page.Root, T($"牌组 {frame.Draw!.Length}", $"Deck {frame.Draw!.Length}"),
            size * new Vector2(.125f, .91f), size.X * .20f, MegaInput.viewDeckAndTabLeft,
            () => { if (Live(page)) browse(WillPile.Deck); });
        if (frame.Visit == Visit.Merchant || frame.Visit == Visit.Rest && !planning)
            NativeChoices.Button(page.Root, frame.Visit == Visit.Rest ? T("跳过", "Skip") : T("离开", "Leave"),
                size * new Vector2(.875f, .91f), size.X * .20f, MegaInput.cancel, () => Pick(page, -1));
    }

    private bool Live(NativeChoices page) =>
        page == ui && page.Alive && !page.Inspector.Active && !sent && seconds > 0;

    private void Pick(NativeChoices page, int slot)
    {
        if (!Live(page) || slot >= 0 && !Available(slot)) return;
        if (slot == WillRun.Stop.Forge)
        {
            browse(WillPile.Forge);
            return;
        }
        sent = true;
        submit(slot);
    }

    private void RewardsScreen(NativeChoices page)
    {
        var cards = frame.Hand!.Select(id => new CardCreationResult(WillCards.Model(id, frame.Form, zh))).ToArray();
        var screen = PreloadManager.Cache.GetScene(NCardRewardSelectionScreen.AssetPaths.First())
            .Instantiate<NCardRewardSelectionScreen>();
        Rewards.Add(screen, page);
        AccessTools.Field(typeof(NCardRewardSelectionScreen), "_options").SetValue(screen, cards);
        AccessTools.Field(typeof(NCardRewardSelectionScreen), "_extraOptions").SetValue(screen,
            new[] { new CardRewardAlternative("Skip", PostAlternateCardRewardAction.None) });
        page.Root.AddChild(screen);
        screen.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        screen.Show();
        foreach (var button in screen.GetNode<Control>("UI/RewardAlternatives").GetChildren()
                     .OfType<NCardRewardAlternativeButton>())
        {
            if (planning) button.GetNode<MegaLabel>("Label").SetTextAutoSize(T("返回", "Back"));
            button.AnimateIn();
        }
        if (!planning)
        {
            string reward = T($"金币 {frame.Gold}（+{frame.Gain}）", $"Gold {frame.Gold} (+{frame.Gain})");
            Line(page, .74f, $"{reward}    {Relic()}", true);
        }
        _ = AwaitChoice(screen, page, cards);
    }

    private async Task AwaitChoice(NCardRewardSelectionScreen screen, NativeChoices page, CardCreationResult[] cards)
    {
        try
        {
            int? index = await screen.OptionSelected();
            if (!Live(page)) return; // Timeout, resize or a later step owns the UI now.
            if (index is >= 0 && index < cards.Length)
            {
                if (screen.GetNodeOrNull<Control>("UI/CardRow")?.GetChildren()
                    .OfType<NCardHolder>().ElementAtOrDefault(index.Value) is { } holder)
                    origins[index.Value] = holder.GlobalPosition;
                Pick(page, index.Value);
            }
            else if (planning)
            {
                planning = false;
                Resize(seconds);
            }
            else Pick(page, -1);
        }
        catch (OperationCanceledException) when (page != ui || !page.Alive) { }
        catch (Exception error)
        {
            Log.Error("[WillOfTheSpire] Card reward: " + error);
            // A presentation failure must not claim that the user chose to skip.
        }
    }

    private static bool CanSelect(NCardRewardSelectionScreen screen, TaskCompletionSource<int?>? selection) =>
        !Rewards.TryGetValue(screen, out var page) ||
        page.Alive && !page.Inspector.Active && selection is { Task.IsCompleted: false };

    [HarmonyPrefix, HarmonyPatch(typeof(NCardRewardSelectionScreen), "SelectCard")]
    private static bool CheckPick(NCardRewardSelectionScreen __instance, TaskCompletionSource<int?>? ____completionSource)
        => CanSelect(__instance, ____completionSource);

    [HarmonyPrefix, HarmonyPatch(typeof(NCardRewardSelectionScreen), "OnAlternateRewardSelected")]
    private static bool CheckSkip(NCardRewardSelectionScreen __instance, TaskCompletionSource<int?>? ____completionSource)
        => CanSelect(__instance, ____completionSource);

    [HarmonyPrefix, HarmonyPatch(typeof(NCardRewardSelectionScreen), "InspectCard")]
    private static bool Inspect(NCardRewardSelectionScreen __instance, NCardHolder __0,
        IReadOnlyList<CardCreationResult> ____options)
    {
        if (!Rewards.TryGetValue(__instance, out var page)) return true;
        var cards = ____options.Select(c => c.Card).ToList();
        if (page.Alive) page.Inspector.Open(cards, cards.FindIndex(c => ReferenceEquals(c, __0.CardModel)));
        return false;
    }

    private Label Line(NativeChoices page, float y, string text, bool accent = false)
    {
        var label = WillHud.Caption(page.Root, page.Size.X < 1350 ? 19 : 24, accent);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.Size = new(page.Size.X * .9f, page.Size.Y * .09f);
        label.Position = new(page.Size.X * .05f, page.Size.Y * y - label.Size.Y / 2);
        label.Text = text;
        return label;
    }

    private string Relic() => frame.Relic switch
    {
        WillRelic.Quill => T("羽笔 · 首轮多抽 1 张", "Quill · Draw 1 extra on round 1"),
        WillRelic.Ember => T("余烬 · 首轮能量 +1", "Ember · +1 Energy on round 1"),
        WillRelic.Hourglass => T("沙漏 · 第二轮能量 +1", "Hourglass · +1 Energy on round 2"),
        _ => ""
    };

    private void Shop(NativeChoices page)
    {
        var size = page.Size;
        page.Banner(T("意志商店", "Merchant"));
        string stock = T($"金币 {frame.Gold}", $"Gold {frame.Gold}") + "    " + Relic();
        var info = Line(page, .21f, stock, true);
        var ids = frame.Hand!.Append(DrillCard.Legacy).ToArray();
        float spacing = Math.Min(size.X * .18f, 325);
        float scale = Math.Min(spacing / 320, size.Y * .37f / 420);
        var merchant = PreloadManager.Cache.GetScene(NStandardMerchantRoom.AssetPaths.First())
            .Instantiate<NStandardMerchantRoom>();
        try
        {
            // Extract only the price displays. Never initialize a player shop or purchase handler.
            var slots = merchant.GetNodeOrNull<NMerchantInventory>("%Inventory")?
                .GetNodeOrNull<Control>("%CharacterCards")?.GetChildren().OfType<NMerchantCard>().ToArray() ?? [];
            for (int i = 0; i < ids.Length; i++)
            {
                int slot = i < frame.Hand!.Length ? i : WillRun.Stop.Power;
                float x = size.X * .5f + (i - 2) * spacing;
                origins[slot] = new(x, size.Y * .44f);
                bool sold = (frame.Sold & (1 << slot)) != 0;
                int price = WillRun.Stop.Price(ids[i]);
                if (!sold)
                    page.Card(ids[i], frame.Form, zh, new(x, size.Y * .44f), scale,
                        () => Pick(page, slot), Available(slot));
                Price(page, slots.ElementAtOrDefault(i), x, sold ? T("已售出", "Sold") : price.ToString(), Available(slot));
            }
        }
        finally { merchant.Free(); }

        void Service(int slot, string title, int price, float x, string key, string description)
        {
            bool sold = (frame.Sold & (1 << slot)) != 0;
            var button = NativeChoices.Button(page.Root, sold ? T("已售出", "Sold") : $"{title} · {price}",
                new(size.X * x, size.Y * .765f), size.X * .26f, key, () => Pick(page, slot), Available(slot));
            button.MouseEntered += () => info.Text = sold ? stock : description;
            button.MouseExited += () => info.Text = stock;
        }
        var potion = frame.Bottle is Brew b ? WillCards.Potion(b, zh) : "";
        if (frame.Belt?.Length == 3) potion = T("药水栏已满", "Belt full");
        Service(WillRun.Stop.Potion, potion, WillRun.Stop.BrewPrice, .215f, MegaInput.selectCard1, potion);
        Service(WillRun.Stop.Forge, T("锻造", "Forge"), WillRun.Stop.ForgePrice, .50f, MegaInput.selectCard2,
            T("升级一张牌", "Upgrade a card"));
        Service(frame.Hand!.Length, T("遗物", "Relic"), WillRun.Stop.Price(null), .785f, MegaInput.selectCard3, Relic());
    }

    private static void Price(NativeChoices page, NMerchantCard? slot, float x, string text, bool available)
    {
        var at = new Vector2(x, page.Size.Y * .65f);
        var label = slot?.GetNodeOrNull<MegaLabel>("%CostLabel");
        if (label is not null)
        {
            label.GetParent().RemoveChild(label);
            page.Root.AddChild(label);
            label.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
            label.SetTextAutoSize(text);
            label.Position = at - label.Size / 2;
            label.Modulate = available ? Colors.White : new Color("ec8888");
            label.Show();
        }
        else
        {
            var fallback = WillHud.Caption(page.Root, 23, available);
            fallback.Text = text;
            fallback.Size = new(150, 42);
            fallback.Position = at - fallback.Size / 2;
        }
    }

    // Visual-only rest options. Vanilla option execution would operate on the climber.
    private sealed class WillOption(string icon) : RestSiteOption(null!)
    {
        public override string OptionId => icon;
        public override Task<bool> OnSelect() => Task.FromResult(false);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NRestSiteButton), "OnRelease")]
    private static bool NotWillOption(NRestSiteButton __instance) => __instance.Option is not WillOption;

    [HarmonyPrefix, HarmonyPatch(typeof(NRestSiteButton), nameof(NRestSiteButton.RefreshTextState))]
    private static bool AvoidRoomDescription(NRestSiteButton __instance) => NotWillOption(__instance);

    private void Camp(NativeChoices page)
    {
        page.Banner(T("篝火", "Rest site"));
        var hint = Line(page, .735f, "");
        void Action(int column, string icon, string name, string description, int slot)
        {
            var button = NRestSiteButton.Create(new WillOption(icon));
            page.Root.AddChild(button);
            var center = page.Size * new Vector2(.17f + .22f * column, .46f);
            button.PivotOffset = button.Size / 2;
            button.Position = center - button.PivotOffset;
            button.Scale = Vector2.One * Math.Min(1, page.Size.X * .20f / Math.Max(1, button.Size.X));
            button.GetNode<MegaLabel>("%Label").SetTextAutoSize(name);
            if (slot == WillRun.Stop.Potion)
                button.GetNode<TextureRect>("%Icon").Texture = ModelDb.Potion<SkillPotion>().Image;
            button.MouseEntered += () => hint.Text = description;
            button.MouseExited += () => hint.Text = "";
            button.Released += _ =>
            {
                if (!Live(page)) return;
                if (slot >= 0) Pick(page, slot);
                else
                {
                    planning = true;
                    Resize(seconds);
                }
            };
            if (slot >= 0 && !Available(slot)) button.Disable();
            else button.Enable();
        }
        Action(0, "CLONE", T("谋划", "Plan"), T("从两张牌中选一张", "Choose one of two cards"), -1);
        Action(1, "SMITH", T("锻造", "Forge"), T("升级一张牌", "Upgrade a card"), WillRun.Stop.Forge);
        Action(2, "COOK", T("炼制", "Brew"), T("获得一瓶随机药水", "Obtain a random potion"), WillRun.Stop.Potion);
        Action(3, "KINDLE", T("蓄谋", "Prepare"), T("下一战首轮能量 +1", "Next battle: +1 Energy on round 1"), frame.Hand!.Length);
    }

    public void Receipt(DuelMessage result)
    {
        if (ui is not { Alive: true } page) return;
        int slot = result.Slot;
        var size = page.Size;
        var destination = size * new Vector2(.125f, .91f);
        if (result.Bottle is Brew bottle)
        {
            var potion = NPotion.Create(WillHud.PotionModelFor(bottle));
            if (potion is null) return;
            potion.ZIndex = 75;
            parent.AddChild(potion);
            potion.Position = size * new Vector2(.5f, .42f) - potion.Size / 2;
            _ = potion.PlayNewlyAcquiredAnimation(null);
            var fade = potion.CreateTween();
            fade.TweenInterval(.45);
            fade.TweenProperty(potion, "modulate:a", 0f, .15);
            fade.TweenCallback(Callable.From(potion.QueueFree));
            return;
        }
        var cardId = slot switch
        {
            WillRun.Stop.Forge when result.Target < frame.Draw!.Length => frame.Draw[result.Target].Plus(),
            WillRun.Stop.Power => DrillCard.Legacy,
            _ when slot < frame.Hand!.Length => frame.Hand[slot],
            _ => (DrillCard?)null
        };
        if (cardId is not DrillCard id) return;
        bool forge = slot == WillRun.Stop.Forge;
        var card = WillCards.Create(id);
        parent.AddChild(card);
        card.ZIndex = 75;
        card.MouseFilter = Control.MouseFilterEnum.Ignore;
        card.Position = origins.GetValueOrDefault(slot, size / 2);
        card.Scale = Vector2.One * (forge ? 1 : .8f);
        WillCards.Paint(card, id, frame.Form, zh, false);
        WillCards.SetTargets(card, pile => pile == PileType.Deck ? destination : null);
        if (forge && NCardSmithVfx.Create(card) is { } sparks)
        {
            sparks.ZIndex = 76;
            parent.AddChild(sparks);
        }
        var motion = card.CreateTween();
        motion.TweenInterval(forge ? .52 : .08);
        motion.TweenCallback(Callable.From(() =>
        {
            if (!card.IsInsideTree()) return;
            if (NCardFlyVfx.Create(card, PileType.Deck, false, ModelDb.Character<Ironclad>().TrailPath) is { } fly)
            {
                fly.ZIndex = 75;
                parent.AddChild(fly);
            }
            else card.QueueFreeSafely();
        }));
    }

    public void Hide()
    {
        var old = ui;
        ui = null;
        timer = null;
        old?.Close();
    }
}
