using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Only borrow the HUD's visual labels. The real buttons and player piles receive no events.
internal sealed class WillHud
{
    private sealed class Counter(Control? native, MegaLabel? number, Label fallback)
    {
        private readonly string? original = number?.Text;
        private string? last;
        public Rect2 Bounds { get; private set; }

        public void Set(string text, string caption, Rect2 rect, Vector2 viewport)
        {
            var actual = native?.GetGlobalRect() ?? default;
            if (!actual.HasArea() && number is not null) actual = number.GetGlobalRect().Grow(22);
            bool usable = native is not null && number is not null && native.IsVisibleInTree() &&
                number.IsVisibleInTree() && actual.HasArea() && new Rect2(Vector2.Zero, viewport).HasPoint(actual.GetCenter());
            Bounds = usable ? actual.Grow(6) : rect;
            fallback.Visible = !usable && (native is not NCombatCardPile || number is null);
            fallback.Position = rect.Position;
            fallback.Size = rect.Size;
            fallback.Text = caption;
            if ((usable || native is NCombatCardPile) && number is not null && number.Text != text)
            {
                number.SetTextAutoSize(text);
                last = text;
            }
        }

        public void Hide()
        {
            Bounds = default;
            fallback.Hide();
        }

        public void Restore()
        {
            if (GodotObject.IsInstanceValid(number) && original is not null && number!.Text == last)
                number.SetTextAutoSize(original);
        }
    }

    private readonly Control layer;
    private readonly bool zh;
    private readonly bool observer;
    private readonly Label heading;
    private readonly Label detail, climber;
    private readonly Counter draw, discard, exhaust, deck, energy, pass;
    private readonly NCombatPilesContainer piles;
    private readonly NCombatPilesContainer? originalPiles;
    private readonly bool pilesVisible;
    private readonly Control? vanillaHand;
    private readonly bool wasVisible;
    private readonly List<Label> enemies = [];
    private readonly List<Label> bottles = [];
    private readonly List<NPotion> potionIcons = [];
    private readonly NEnergyCounter? remoteEnergy;
    private readonly TextureRect? remoteEnd;
    private readonly Label? remoteEndText;
    private int lastRound = -1;
    private readonly bool remote;
    public LinkPhase Controller { get; set; } = LinkPhase.Live;
    private int hoveredPile = -1;
    private Tween? pulse;
    private Control? hoveredIcon;
    private NThoughtBubbleVfx? notice;

    public static Label Caption(Control parent, int fontSize, bool accent = false)
    {
        var label = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ClipText = true
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", new Color(accent ? "ffe499" : "fff5db"));
        label.AddThemeColorOverride("font_outline_color", new Color("151726"));
        label.AddThemeConstantOverride("outline_size", 6);
        parent.AddChild(label);
        return label;
    }

    public WillHud(Control layer, NCombatRoom? room, bool zh, bool observer, bool remote)
    {
        this.layer = new Control { Size = layer.Size, Visible = false };
        layer.AddChild(this.layer);
        layer = this.layer;
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        this.zh = zh;
        this.observer = observer;
        this.remote = remote;
        var ui = room?.Ui;
        Counter Borrow(Control? node, string field) => new(node,
            node is null ? null : WillCards.Part<MegaLabel>(node, field), Caption(layer, 23, true));
        // A remote Will has no local player. Use the same visual-only pile buttons
        // on both clients, never Initialize(player) or subscribe to their real piles.
        piles = PreloadManager.Cache.GetScene(NCombatPilesContainer.scenePath).Instantiate<NCombatPilesContainer>();
        layer.AddChild(piles);
        piles.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        piles.Disable();
        piles.ExhaustPile.Hide();
        draw = Borrow(piles.DrawPile, "_countLabel");
        discard = Borrow(piles.DiscardPile, "_countLabel");
        exhaust = Borrow(piles.ExhaustPile, "_countLabel");
        deck = Borrow(ui is null ? null : NRun.Instance?.GlobalUi.TopBar.Deck, "_countLabel");
        originalPiles = ui is null ? null : WillCards.Part<NCombatPilesContainer>(ui, "_combatPilesContainer");
        pilesVisible = originalPiles?.Visible == true;
        pass = Borrow(ui?.EndTurnButton, "_label");
        if (remote)
        {
            // The stock counter normally subscribes to PlayerCombatState. Mount its
            // scene as a view, with the label driven only by the remote snapshot.
            var energyScene = ModelDb.Character<Ironclad>().EnergyCounterPath;
            remoteEnergy = DetachedScreens.Mark(PreloadManager.Cache.GetScene(energyScene).Instantiate<NEnergyCounter>());
            layer.AddChild(remoteEnergy);
            remoteEnergy.SetProcess(false);
            remoteEnergy.Show();
            remoteEnergy.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
            energy = new Counter(remoteEnergy, remoteEnergy.GetNode<MegaLabel>("Label"), Caption(layer, 23, true));
            remoteEnd = new TextureRect
            {
                Texture = PreloadManager.Cache.GetCompressedTexture2D(NEndTurnButton.AssetPaths.First()),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            layer.AddChild(remoteEnd);
            remoteEndText = Caption(remoteEnd, 22);
            remoteEndText.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        }
        else energy = Borrow(ui is null ? null : WillCards.Part<NEnergyCounter>(ui, "_energyCounter"), "_label");
        heading = Caption(layer, 30, true);
        detail = Caption(layer, 22);
        climber = Caption(layer, 20);
        vanillaHand = ui?.Hand.CardHolderContainer;
        if (vanillaHand is not null)
        {
            wasVisible = vanillaHand.Visible;
            vanillaHand.Hide();
        }
    }

    private string T(string cn, string en) => zh ? cn : en;

    public void Hide()
    {
        lastRound = -1;
        layer.Hide();
    }

    public Vector2? RemoteTargetPosition(PileType pile)
    {
        var size = layer.GetViewportRect().Size;
        return pile switch
        {
            PileType.Draw => draw.Bounds.GetCenter(),
            PileType.Discard => discard.Bounds.GetCenter(),
            PileType.Play => size * new Vector2(.5f, .48f),
            _ => null
        };
    }

    internal static PotionModel PotionModelFor(Brew id) => id switch
    {
        Brew.Fury => ModelDb.Potion<FlexPotion>(),
        Brew.Guard => ModelDb.Potion<BlockPotion>(),
        Brew.Might => ModelDb.Potion<StrengthPotion>(),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    public void Empty(WillPile pile)
    {
        if (GodotObject.IsInstanceValid(notice) && notice!.IsVisibleInTree()) return;
        string text = pile switch
        {
            WillPile.Draw => new LocString("combat_messages", "OPEN_EMPTY_DRAW").GetFormattedText(),
            WillPile.Discard => new LocString("combat_messages", "OPEN_EMPTY_DISCARD").GetFormattedText(),
            _ => T("消耗堆为空。", "The exhaust pile is empty.")
        };
        var side = pile == WillPile.Draw ? DialogueSide.Left : DialogueSide.Right;
        notice = NThoughtBubbleVfx.Create(text, side, 2);
        if (notice is not null) layer.AddChild(notice);
    }

    public void HoverPile(int index)
    {
        if (index == hoveredPile) return;
        hoveredPile = index;
        pulse?.Kill();
        if (hoveredIcon is not null) hoveredIcon.Scale = Vector2.One;
        NCombatCardPile? pile = index switch
        {
            0 => piles.DrawPile, 1 => piles.DiscardPile, 2 => piles.ExhaustPile, _ => null
        };
        hoveredIcon = pile is null ? null : WillCards.Part<Control>(pile, "_icon");
        if (hoveredIcon is null) return;
        pulse = hoveredIcon.CreateTween();
        pulse.TweenProperty(hoveredIcon, "scale", Vector2.One * 1.12f, .11);
    }

    public void Update(DuelMessage view, int seconds)
    {
        layer.Show();
        originalPiles?.Hide();
        var size = layer.GetViewportRect().Size;
        float w = size.X, h = size.Y;
        if (lastRound != view.Round)
        {
            lastRound = view.Round;
            if (NPlayerTurnBanner.Create(view.Round) is { } banner)
            {
                layer.AddChild(banner);
                banner.GetNode<MegaLabel>("Label").SetTextAutoSize(T("意志回合", "Will turn"));
            }
        }
        heading.Position = new(0, h * .105f);
        heading.Size = new(w, 52);
        detail.Position = heading.Position + Vector2.Down * 48;
        detail.Size = new(w, 42);
        heading.Text = T($"尖塔意志    第 {view.Round} 轮    {seconds} 秒",
            $"Will of the Spire    Round {view.Round}    {seconds}s");
        detail.Text = view.Form switch
        {
            Avatar.CeremonialBeast => T($"仪式兽 · 踏地铜环    攻击 {view.Attacks} / 2",
                $"Ceremonial Beast · Brass Ring    Attacks {view.Attacks} / 2"),
            Avatar.LagavulinMatriarch => T($"乐加维林主母 · 浅眠    攻击 {view.Attacks}    技能 {view.Skills}",
                $"Matriarch · Light Sleep    Attacks {view.Attacks}    Skills {view.Skills}"),
            Avatar.WaterfallGiant => T($"瀑布巨人 · 泄压阀    压力 {view.Pressure}",
                $"Waterfall Giant · Valve    Pressure {view.Pressure}"),
            Avatar id => Describe(AvatarKit.For(id), view),
            _ => ""
        };
        if (observer && view.Form is null) detail.Text = T("等待尖塔意志出牌", "Waiting for the Will");
        if (Controller == LinkPhase.Delegated) detail.Text = T("尖塔意志 · 自动接管", "Will of the Spire · Autopilot");
        if (Controller == LinkPhase.Waiting) detail.Text = T("连接中断 · 等待意志回应", "Connection interrupted · Waiting for the Will");
        if (view.Legacies > 0) detail.Text += T($"    死亡馈赠 ×{view.Legacies}", $"    Death's Gift ×{view.Legacies}");
        var belt = view.Belt ?? [];
        while (bottles.Count < belt.Length)
        {
            var icon = NPotion.Create(PotionModelFor(belt[bottles.Count]))
                ?? throw new InvalidOperationException("Missing potion display.");
            layer.AddChild(icon);
            potionIcons.Add(icon);
            bottles.Add(Caption(layer, 20, true));
        }
        for (int i = 0; i < bottles.Count; i++)
        {
            var bottle = bottles[i];
            var icon = potionIcons[i];
            bottle.Visible = icon.Visible = i < belt.Length;
            if (!bottle.Visible) continue;
            var model = PotionModelFor(belt[i]);
            if (!ReferenceEquals(model, icon.Model)) icon.Model = model;
            var y = h * .10f + 60 * i;
            icon.Position = new Vector2(45, y + 26) - icon.Size / 2;
            bottle.Size = new(152, 52);
            bottle.Position = new(78, y);
            bottle.Text = WillCards.Potion(belt[i], zh);
        }
        string end = observer ? T("等待中", "Waiting") : T("结束回合", "End Turn");
        int n = view.Deck?.Length ?? 0;
        if (observer || n == 0) deck.Hide();
        else deck.Set($"{n}", T($"牌组 {n}", $"Deck {n}"), new(w - 156, 4, 144, 62), size);
        n = view.Draw!.Length;
        draw.Set($"{n}", T($"抽牌堆 {n}", $"Draw {n}"), new(8, h - 99, 150, 74), size);
        n = view.Discard!.Length;
        discard.Set($"{n}", T($"弃牌堆 {n}", $"Discard {n}"), new(w - 158, h - 99, 150, 74), size);
        n = view.Exhaust!.Length;
        if (n > 0)
        {
            // Bounds settle after the native exhaust button slides in.
            if (!piles.ExhaustPile.Visible) piles.ExhaustPile.AnimIn();
            exhaust.Set($"{n}", T($"消耗堆 {n}", $"Exhaust {n}"), new(w - 158, h - 171, 150, 62), size);
        }
        else
        {
            piles.ExhaustPile.Hide();
            exhaust.Hide();
        }
        if (remoteEnergy is not null)
        {
            remoteEnergy.Position = new Vector2(112, h - 196) - remoteEnergy.Size / 2;
            remoteEnergy.Modulate = view.Energy == 0 ? Colors.LightGray : Colors.White;
        }
        energy.Set($"{view.Energy}/3", T($"能量 {view.Energy}", $"Energy {view.Energy}"), new(14, h - 232, 160, 88), size);
        if (remoteEnd is not null)
        {
            remoteEnd.Position = new(w - 221, h - 300);
            remoteEnd.Size = new(224, 104);
            remoteEndText!.Text = end;
            pass.Hide();
        }
        else pass.Set(end, end, new(w - 193, h - 295, 180, 90), size);
        if (!remote) return;
        var body = view.Climber;
        climber.Position = new(0, 10);
        climber.Size = new(w, 48);
        climber.Text = T($"爬塔者    生命 {body.Hp}/{body.MaxHp}    格挡 {body.Block}    能量 {body.Energy}",
            $"Climber    HP {body.Hp}/{body.MaxHp}    Block {body.Block}    Energy {body.Energy}");
        var targets = view.Enemies!;
        while (enemies.Count < targets.Length) enemies.Add(Caption(layer, 20));
        int cols = Math.Clamp(targets.Length, 1, 4);
        int rows = (targets.Length + cols - 1) / cols;
        for (int i = 0; i < enemies.Count; ++i)
        {
            var label = enemies[i];
            label.Visible = i < targets.Length;
            if (!label.Visible) continue;
            var e = targets[i];
            label.AddThemeFontSizeOverride("font_size", w / cols < 375 || rows > 2 ? 16 : 21);
            label.Size = new(w * .9f / cols, h * .38f / rows);
            label.Position = new(w * .05f + i % cols * label.Size.X, h * .25f + i / cols * label.Size.Y);
            label.Text = $"{i + 1}. {e.Name}   HP {e.Hp}" + (e.Protected ? T(" · 不屈", " · Defiance") : "") + "\n" +
                e.Intent.Describe(zh) + "\n" +
                T($"格挡 {e.Block}  力量 {e.Strength}  虚弱 {e.Weak}  易伤 {e.Vulnerable}",
                  $"Block {e.Block}  STR {e.Strength}  Weak {e.Weak}  Vuln {e.Vulnerable}");
        }
    }

    private string Describe(AvatarKit kit, DuelMessage frame)
    {
        string trait = T(kit.Trait, kit.English);
        if (kit.Id == Avatar.TestSubject)
            trait = (frame.Round % 3) switch
            {
                1 => T("首张单怪牌：临力 +2", "First target: +2 temporary STR"),
                2 => T("首张单怪牌：格挡 +8", "First target: +8 Block"),
                _ => T("首张单怪牌：恢复 5 生命", "First target: heal 5 HP")
            };
        if (frame.Discount) trait = T("下一张技能费用 -1", "Next Skill costs 1 less");
        return T($"{kit.Name} · {kit.Relic}    {trait}", $"{kit.Id}    {trait}");
    }

    public void PotionUsed(int slot, int target)
    {
        if ((uint)slot >= potionIcons.Count || !potionIcons[slot].Visible) return;
        var icon = potionIcons[slot];
        icon.DoBounce();
        if (NPotionFlashVfx.Create(icon) is { } flash) icon.AddChild(flash);
        Highlight(target);
    }

    public int PotionAt(Vector2 point) =>
        bottles.FindIndex(label => label.Visible && label.GetGlobalRect().GrowIndividual(70, 0, 0, 0).HasPoint(point));
    public void SelectPotion(int slot)
    {
        for (int i = 0; i < bottles.Count; ++i)
        {
            bottles[i].Modulate = potionIcons[i].Modulate = i == slot ? new Color("66fff2") : Colors.White;
            if (i == slot) potionIcons[i].DoBounce();
        }
    }

    public bool EndAt(Vector2 point) => (remoteEnd?.GetGlobalRect() ?? pass.Bounds).HasPoint(point);
    public int PileAt(Vector2 point) => draw.Bounds.HasPoint(point) ? 0 :
        discard.Bounds.HasPoint(point) ? 1 : exhaust.Bounds.HasPoint(point) ? 2 : deck.Bounds.HasPoint(point) ? 3 : -1;
    public int RemoteTarget(Vector2 point) =>
        enemies.FindIndex(label => label.Visible && label.GetGlobalRect().HasPoint(point));

    public void Highlight(int target)
    {
        for (int i = 0; i < enemies.Count; i++)
            enemies[i].Modulate = i == target ? new Color("ffce6a") : Colors.White;
    }

    public void Restore()
    {
        if (GodotObject.IsInstanceValid(vanillaHand)) vanillaHand!.Visible = wasVisible;
        if (GodotObject.IsInstanceValid(originalPiles)) originalPiles!.Visible = pilesVisible;
        foreach (var c in new[] { deck, energy, pass }) c.Restore();
    }
}
