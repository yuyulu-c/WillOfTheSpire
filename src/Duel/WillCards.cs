using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

[HarmonyPatch]
internal static class WillCards
{
    public static (string Name, string Body) Text(DrillCard card, Avatar? form, bool zh)
    {
        var tactic = TurnDeck.Recipe(form);
        int p = card.Upgraded() ? 1 : 0;
        var (name, text) = card.Base() switch
        {
            DrillCard.Chorus => zh ? ("共声", $"临力 +{2+p}，另一只临力 +1。单怪改为获得 1 易伤。") : ("Chorus", $"Gain {2+p} temp STR. Another gains 1. Alone: gain 1 Vulnerable."),
            DrillCard.Substitute => zh ? ("替祭", $"格挡 +{8+3*p}，另一只非致死失去 2 生命。单怪格挡 +{4+3*p}。") : ("Proxy", $"Gain {8+3*p} Block. Another loses 2 HP nonlethally. Alone: {4+3*p} Block."),
            DrillCard.Enlist => zh ? ("入列", "召唤一名跟随者，获得 1 易伤。") : ("Enlist", "Summon a follower with 1 Vulnerable."),
            DrillCard.Peel => zh ? ("剥膜", $"临力 +{2+p}。移除一层薄膜再 +2，否则易伤 +1。") : ("Peel", $"Gain {2+p} temp STR. Remove a barrier for 2 more, or gain 1 Vulnerable."),
            DrillCard.Glide => zh ? ("滑面", $"格挡 +{5+3*p}，虚弱 +1。") : ("Glide", $"Gain {5+3*p} Block and 1 Weak."),
            DrillCard.Shed => zh ? ("换壳", $"消耗一张基础牌。获得 {2+p} 层薄膜，每层抵消 4 攻击伤害。消耗。") : ("Shed", $"Exhaust a basic card. Gain {2+p} barriers against 4 attack damage each. Exhaust."),
            DrillCard.Hum => zh ? ("低鸣", $"临力 +{1+p}，易伤 +1。") : ("Hum", $"Gain {1+p} temp STR and 1 Vulnerable."),
            DrillCard.Float => zh ? ("浮游", $"格挡 +{6+3*p}，虚弱 +1。") : ("Float", $"Gain {6+3*p} Block and 1 Weak."),
            DrillCard.Ebb => zh ? ("退潮", $"格挡 +{10+4*p}。本轮第二次被攻击后失去剩余格挡。消耗。") : ("Ebb", $"Gain {10+4*p} Block. Lose remaining Block after second attack. Exhaust."),
            DrillCard.Clause => zh ? ("附款", $"临力 +{3+p}，易伤 +1。") : ("Clause", $"Gain {3+p} temp STR and 1 Vulnerable."),
            DrillCard.Errata => zh ? ("勘误", $"格挡 +{8+3*p}。可消耗一张基础牌抽 1 张。") : ("Errata", $"Gain {8+3*p} Block. May exhaust a basic to draw 1."),
            DrillCard.Sign => zh ? ("落款", "预告：怪物阶段结束时若目标存活，爬塔者获得 1 虚弱。消耗。") : ("Sign", "If the target survives this enemy turn, apply 1 Weak to the climber. Exhaust."),
            DrillCard.Hunger => zh ? ("饥迫", $"临力 +{2+p}。可消耗另一张牌再 +2。") : ("Hunger", $"Gain {2+p} temp STR. May exhaust a card for 2 more."),
            DrillCard.Sand => zh ? ("吞沙", $"格挡 +{9+3*p}，虚弱 +1。消耗。") : ("Sand", $"Gain {9+3*p} Block and 1 Weak. Exhaust."),
            DrillCard.Sink => zh ? ("深陷", $"格挡 +{4+3*p}。可消耗至多两张其他牌，每张再 +4。消耗。") : ("Sink", $"Gain {4+3*p} Block. Exhaust up to 2 other cards for 4 more each. Exhaust."),
            DrillCard.Claw => zh ? ("抬钳", $"临力 +{3+p}，易伤 +1。") : ("Claw", $"Gain {3+p} temp STR and 1 Vulnerable."),
            DrillCard.Armor => zh ? ("侧甲", $"格挡 +{9+3*p}，虚弱 +1。") : ("Armor", $"Gain {9+3*p} Block and 1 Weak."),
            DrillCard.Swap => zh ? ("错位", $"转移至多 {10+4*p} 格挡，每 4 点临力 +1。单怪：格挡 +{6+3*p}，易伤 +1。") : ("Swap", $"Move up to {10+4*p} Block. Gain 1 temp STR per 4. Alone: {6+3*p} Block, 1 Vulnerable."),
            DrillCard.Order => zh ? ("号令", $"临力 +{4+p}，易伤 +1。") : ("Order", $"Gain {4+p} temp STR and 1 Vulnerable."),
            DrillCard.Honor => zh ? ("授勋", $"格挡 +{10+3*p}，虚弱 +1。") : ("Honor", $"Gain {10+3*p} Block and 1 Weak."),
            DrillCard.Edict => zh ? ("敕令", $"全体临力 +{2+p}，目标再 +2 并清空格挡。消耗。") : ("Edict", $"All gain {2+p} temp STR. Target gains 2 more and loses all Block. Exhaust."),
            DrillCard.Overload => zh ? ("过载", $"临力 +{3+p}，非致死失去 2 生命。") : ("Overload", $"Gain {3+p} temp STR. Lose 2 HP nonlethally."),
            DrillCard.Grow => zh ? ("增殖", $"格挡 +{9+3*p}，恢复 3 生命，虚弱 +1。") : ("Grow", $"Gain {9+3*p} Block, heal 3 HP. Gain 1 Weak."),
            DrillCard.Revert => zh ? ("逆分化", $"格挡 +{6+3*p}，可消耗另一张牌恢复 6 生命。消耗。") : ("Revert", $"Gain {6+3*p} Block. May exhaust a card to heal 6. Exhaust."),
            DrillCard.Etch => zh ? ("刻痕", $"临力 +{3+p}，易伤 +1。") : ("Etch", $"Gain {3+p} temp STR and 1 Vulnerable."),
            DrillCard.Delay => zh ? ("缓行", $"格挡 +{11+3*p}，虚弱 +1。") : ("Delay", $"Gain {11+3*p} Block and 1 Weak."),
            DrillCard.Swing => zh ? ("回摆", $"格挡 +{6+3*p}，下个意志回合开始再 +9。消耗。") : ("Swing", $"Gain {6+3*p} Block and 9 more next Will turn. Exhaust."),
            DrillCard.Rage => zh ? ("暴怒", $"获得 {1+p} 力量和 1 易伤。") : ("Rage", $"Gain {1+p} Strength and 1 Vulnerable."),
            DrillCard.Wall => zh ? ("铁壁", $"获得 {10+4*p} 格挡和 2 虚弱。") : ("Wall", $"Gain {10+4*p} Block and 2 Weak."),
            DrillCard.Prepare => zh ? ("蓄势待发", $"下轮获得 {2+p} 点额外能量。消耗。") : ("Prepare", $"Gain {2+p} extra Energy next round. Exhaust."),
            DrillCard.Stamp => zh ? ("催踏", $"本轮获得 {2+p} 力量。获得 1 易伤。") : ("Stamp", $"Gain {2+p} temporary Strength and 1 Vulnerable."),
            DrillCard.Brake => zh ? ("收步", $"获得 {7+3*p} 格挡和 1 虚弱。") : ("Brake", $"Gain {7+3*p} Block and 1 Weak."),
            DrillCard.Charge => zh ? ("冲线", $"本轮获得 {3+p} 力量。清空并封锁本轮格挡。消耗。") : ("Charge", $"Gain {3+p} temporary Strength. Lose and prevent Block this round. Exhaust."),
            DrillCard.Awaken => zh ? ("唤醒", $"本轮获得 {3+p} 力量。获得 1 易伤。") : ("Awaken", $"Gain {3+p} temporary Strength and 1 Vulnerable."),
            DrillCard.Curl => zh ? ("蜷伏", $"获得 {8+3*p} 格挡和 1 虚弱。") : ("Curl", $"Gain {8+3*p} Block and 1 Weak."),
            DrillCard.Dream => zh ? ("蓄梦", $"消耗手中的一张攻击牌。下轮额外抽 {2+p} 张。消耗。") : ("Dream", $"Exhaust an Attack. Draw {2+p} extra next round. Exhaust."),
            DrillCard.Surge => zh ? ("喷涌", $"本轮获得 {1+p} 加压力值的力量。获得 1 易伤。清空压力。") : ("Surge", $"Gain {1+p} temporary Strength plus Pressure and 1 Vulnerable. Clear Pressure."),
            DrillCard.Seal => zh ? ("封阀", $"获得 {6+3*p} 格挡和 1 虚弱。压力加 1。") : ("Seal", $"Gain {6+3*p} Block and 1 Weak. Add 1 Pressure."),
            DrillCard.Vent => zh ? ("紧急泄压", $"获得 {4+3*p} 格挡，每点压力额外获得 3 格挡。清空压力。消耗。") : ("Vent", $"Gain {4+3*p} Block plus 3 per Pressure. Clear Pressure. Exhaust."),
            DrillCard.Horn => zh ? ("战争号角", $"所有怪物本轮获得 {2+p} 力量。清空并封锁本轮格挡。") : ("War Horn", $"All enemies gain {2+p} temporary Strength. Lose and prevent Block this round."),
            DrillCard.Reprieve => zh ? ("苟延残喘", $"恢复 {6+3*p} 生命。下轮小队准备前获得 1 易伤。") : ("Reprieve", $"Heal {6+3*p} HP. Gain 1 Vulnerable before the next climber turn."),
            DrillCard.Brambles => zh ? ("荆棘丛生", $"本轮获得 {2+p} 荆棘。获得 3 脆弱。") : ("Brambles", $"Gain {2+p} Thorns this round. Gain 3 Frail."),
            DrillCard.Sacrifice => zh ? ("血肉献祭", $"首个目标失去至多 {TurnDeck.BloodPrice(card)} 生命。每失去 2，另一只怪物临力 +1。消耗。") :
                ("Sacrifice", $"First enemy loses up to {TurnDeck.BloodPrice(card)} HP. Give a second enemy 1 temp STR per 2 HP lost. Exhaust."),
            DrillCard.Defiance => zh ? ("不屈意志", "本轮首次受到致命伤害时保留 1 生命。不替代原生复活。消耗。") :
                ("Defiance", "Survive the first lethal hit this round at 1 HP. Does not replace a revival. Exhaust."),
            DrillCard.LastStand => zh ? ("绝境反扑", $"非首领战仅剩一只怪物时，临力 +{4+2*p}，易伤 +1。消耗。") : ("Last Stand", $"Last enemy outside boss fights: +{4+2*p} temporary STR, 1 Vulnerable. Exhaust."),
            DrillCard.Cornered => zh ? ("困兽之斗", $"本轮获得 {1+p} 力量。每损失 25% 生命再加 1。获得 1 易伤。") : ("Cornered", $"Gain {1+p} temporary Strength plus 1 per 25% HP lost. Gain 1 Vulnerable."),
            DrillCard.Tactics when tactic == Tactic.Trim => zh ? ("战术部署", $"抽 {2+p} 张牌。可先消耗另一张手牌，多抽 1 张。") : ("Tactics", $"Draw {2+p}. You may exhaust another card first to draw 1 more."),
            DrillCard.Tactics when tactic == Tactic.Dispatch => zh ? ("战术部署", $"抽 {2+p} 张牌。其中一张可保留至下轮。") : ("Tactics", $"Draw {2+p}. You may retain one of them for a round."),
            DrillCard.Tactics when tactic == Tactic.Plan => zh ? ("战术部署", $"抽 {1+p} 张牌。下轮额外抽 2 张。") : ("Tactics", $"Draw {1+p}. Draw 2 extra next round."),
            DrillCard.Tactics => zh ? ("战术部署", $"抽 {2+p} 张牌。若本轮打出过攻击，再抽 1 张。") : ("Tactics", $"Draw {2+p}. Draw 1 more if you attacked this round."),
            DrillCard.Legacy => zh ? ("死亡馈赠", "每轮首次有怪物死亡时，其他怪物失去 2 生命，存活者获得 1 力量。") :
                ("Death's Gift", "On the first enemy death each round, others lose 2 HP. Survivors gain 1 Strength."),
            _ => throw new ArgumentOutOfRangeException(nameof(card))
        };
        return (p > 0 ? name + "+" : name, text);
    }

    public static string Potion(Brew potion, bool zh) => potion switch
    {
        Brew.Fury => zh ? "临时力量 +4" : "Temp STR +4",
        Brew.Guard => zh ? "格挡 +12" : "Block +12",
        Brew.Might => zh ? "力量 +1" : "Strength +1",
        _ => throw new ArgumentOutOfRangeException(nameof(potion))
    };

    // Grid holders are recycled as the player scrolls. Bind to each detached model, not
    // to its temporary NCard node, and never give it a player or a simulation pile.
    private sealed record Face(DrillCard Card, Avatar? Form, bool Zh, bool Discount = false, Func<PileType, Vector2?>? Targets = null);
    private static readonly ConditionalWeakTable<CardModel, Face> Faces = new();

    internal static CardModel Model(DrillCard card, Avatar? form, bool zh)
    {
        CardModel template = card.Base() is DrillCard.Legacy or DrillCard.Enlist ? ModelDb.Card<Inflame>() :
            TurnDeck.IsAttack(card) ? ModelDb.Card<StrikeIronclad>() : ModelDb.Card<DefendIronclad>();
        var model = template.ToMutable();
        Faces.Add(model, new(card, form, zh));
        return model;
    }

    public static NCard Create(DrillCard card) =>
        NCard.Create(Model(card, null, false)) ?? throw new InvalidOperationException("Card scene unavailable.");

    // The selector has no NCombatRoom. Supply only the missing visual targets;
    // leave the game's own play tween, trail, timing and cleanup intact.
    [HarmonyPrefix, HarmonyPatch(typeof(PileTypeExtensions), nameof(PileTypeExtensions.GetTargetPosition))]
    private static bool Target(PileType __0, NCard? __1, ref Vector2 __result)
    {
        if (__1?.Model is not { } model || !Faces.TryGetValue(model, out var face) ||
            face.Targets is null) return true;
        if (face.Targets(__0) is not Vector2 destination) return true;
        __result = destination;
        return false;
    }

    public static void SetTargets(NCard node, Func<PileType, Vector2?> targets)
    {
        if (node.Model is { } model && Faces.TryGetValue(model, out var face))
            Faces.AddOrUpdate(model, face with { Targets = targets });
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NHandCardHolder), nameof(NHandCardHolder.UpdateCard))]
    private static bool RefreshHand(NHandCardHolder __instance)
    {
        // A display card has no owner. Vanilla CanPlay would ask the climber for energy.
        var node = __instance.CardNode;
        if (node?.Model is not { } model || !Faces.TryGetValue(model, out _)) return true;
        if (node.IsNodeReady()) node.UpdateVisuals(PileType.None, CardPreviewMode.None);
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NCardHolder), "CreateHoverTips")]
    private static bool WithoutTemplateTips(NCardHolder __instance) =>
        __instance.CardNode?.Model is not { } model || !Faces.TryGetValue(model, out _);

    [HarmonyPrefix, HarmonyPatch(typeof(NCard), nameof(NCard.UpdateVisuals))]
    private static void NeutralPile(NCard __instance, ref PileType pileType)
    {
        if (__instance.Model is { } model && Faces.TryGetValue(model, out _)) pileType = PileType.None;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(NCard), nameof(NCard.UpdateVisuals))]
    private static void RefreshFace(NCard __instance)
    {
        if (__instance.IsNodeReady() && __instance.Model is { } model && Faces.TryGetValue(model, out var face))
            DrawLabels(__instance, face);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NInspectCardScreen), "UpdateCardDisplay")]
    private static bool Inspect(List<CardModel> ____cards, int ____index, NCard ____card, NTickbox ____upgradeTickbox)
    {
        if (____cards is null || (uint)____index >= ____cards.Count || !Faces.TryGetValue(____cards[____index], out var face)) return true;
        var id = ____upgradeTickbox.IsTicked ? face.Card.Plus() : face.Card;
        ____card.Model = Model(id, face.Form, face.Zh);
        ____card.UpdateVisuals(PileType.None, CardPreviewMode.None);
        return false;
    }

    internal static T? Part<T>(object owner, string name) where T : class
    {
        for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
            if (type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                ?.GetValue(owner) is T value) return value;
        return null;
    }

    private static T Label<T>(NCard card, string field) where T : class =>
        Part<T>(card, field) ?? throw new MissingFieldException(nameof(NCard), field);

    public static void Paint(NCard node, DrillCard card, Avatar? avatar, bool zh, bool playable)
    {
        Faces.AddOrUpdate(node.Model!, new(card, avatar, zh));
        node.UpdateVisuals(PileType.None, CardPreviewMode.None);
        Highlight(node, playable);
    }

    // The native pool can reload a portrait without going through UpdateVisuals.
    [HarmonyPostfix, HarmonyPatch(typeof(NCard), "UpdatePortrait")]
    private static void RefreshPortrait(NCard __instance)
    {
        if (__instance.Model is { } model && Faces.TryGetValue(model, out var face))
            __instance.SetPortraitTexture(WillPortraits.Find(face.Card) ?? (portrait ??= Spire()));
    }

    private static void DrawLabels(NCard node, Face face)
    {
        var (name, body) = Text(face.Card, face.Form, face.Zh);
        var title = Label<MegaLabel>(node, "_titleLabel");
        title.SetTextAutoSize(name);
        title.AddThemeColorOverride("font_color", face.Card.Upgraded() ? StsColors.green : StsColors.cream);
        Label<MegaRichTextLabel>(node, "_descriptionLabel").SetTextAutoSize(body);
        SetCost(node, face.Card, face.Discount);
    }

    public static void SetCost(NCard node, DrillCard card, bool discount)
    {
        int value = TurnDeck.Cost(card) - (discount && TurnDeck.IsSkill(card) ? 1 : 0);
        if (node.Model is { } model && Faces.TryGetValue(model, out var face) && face.Discount != discount)
            Faces.AddOrUpdate(node.Model, face with { Discount = discount });
        var cost = Label<MegaLabel>(node, "_energyLabel");
        cost.SetTextAutoSize(Math.Max(0, value).ToString());
        cost.AddThemeColorOverride("font_color", value < TurnDeck.Cost(card) ? StsColors.green : StsColors.cream);
    }

    public static void Highlight(NCard node, bool on)
    {
        if (on)
        {
            node.CardHighlight.Modulate = NCardHighlight.playableColor;
            node.CardHighlight.AnimShow();
        }
        else node.CardHighlight.AnimHideInstantly();
    }

    private static ImageTexture? portrait;
    private static ImageTexture Spire()
    {
        // Only used for missing or rejected art, including pile previews.
        using var image = new Image();
        var result = image.LoadSvgFromString("""
            <svg xmlns="http://www.w3.org/2000/svg" width="504" height="380" viewBox="0 0 504 380">
            <defs><linearGradient id="sky" x2="0" y2="1">
            <stop stop-color="#142233"/><stop offset="1" stop-color="#4fa9a4"/></linearGradient></defs>
            <path fill="url(#sky)" d="M0 0H504V380H0Z"/>
            <circle cx="252" cy="171" r="112" fill="none" stroke="#edce86" stroke-width="3"/>
            <circle cx="252" cy="171" r="99" fill="#e5ad58"/>
            <path fill="#45797a" d="M0 164L140 238 195 195 285 270 397 180 504 211V380H0Z"/>
            <path fill="#204153" d="M0 214L114 266 156 259 268 314 411 238 504 206V380H0Z"/>
            <path fill="#132439" d="M0 306L155 268 186 231 178 225 206 211 214 150 204 140 232 121 252 18 271 120 297 132 279 151 299 217 330 229 319 240 347 272 504 305V380H0Z"/>
            <path fill="#356374" d="M252 20L269 121 246 137 265 161 280 220 252 245 266 273 223 344 239 261 214 219 240 201 230 142Z"/>
            <path fill="#ffe19a" d="M252 100L261 131 252 158 243 131ZM214 208L282 166 285 177 210 219ZM222 252L308 222 312 229 226 260Z"/>
            </svg>
            """);
        if (result != Error.Ok)
        {
            using var fallback = Image.CreateEmpty(256, 192, false, Image.Format.Rgba8);
            fallback.Fill(new Color("285868"));
            return ImageTexture.CreateFromImage(fallback);
        }
        return ImageTexture.CreateFromImage(image);
    }
}
