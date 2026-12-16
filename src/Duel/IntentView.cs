using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace WillOfTheSpire.Duel;

// Mirror only labels that have actually been revealed. No NextMove or prediction calls.
internal readonly record struct IntentView(ushort Icons, string? Amount)
{
    private static readonly (IntentType Type, string Zh, string En)[] IconsByBit =
    [
        (IntentType.Attack, "攻击", "Attack"), (IntentType.Buff, "强化", "Buff"),
        (IntentType.Debuff, "减益", "Debuff"), (IntentType.DebuffStrong, "强力减益", "Strong debuff"),
        (IntentType.Defend, "防御", "Defend"), (IntentType.Escape, "逃跑", "Escape"),
        (IntentType.Heal, "治疗", "Heal"), (IntentType.Summon, "召唤", "Summon"),
        (IntentType.Sleep, "休眠", "Sleep"), (IntentType.Stun, "眩晕", "Stun"),
        (IntentType.StatusCard, "状态牌", "Status"), (IntentType.CardDebuff, "削弱卡牌", "Weaken cards"),
        (IntentType.DeathBlow, "致命一击", "Death blow")
    ];

    public bool Attacking => (Icons & (1 | (1 << 12))) != 0;

    internal static IntentView Pack(IEnumerable<(IntentType Type, string? Label)> visible)
    {
        ushort bits = 0;
        string? amount = null;
        foreach (var (type, text) in visible)
        {
            if (type is IntentType.Hidden or IntentType.Unknown) return default;
            int bit = Array.FindIndex(IconsByBit, item => item.Type == type);
            if (bit < 0) continue;
            bits |= (ushort)(1 << bit);
            if (type is IntentType.Attack or IntentType.DeathBlow &&
                text is { Length: > 0 and <= 16 } && text.All(c => char.IsAsciiDigit(c) || c is ' ' or 'x' or 'X' or '×'))
                amount = text;
        }
        return new(bits, amount);
    }

    internal static IntentView From(NCreature? node)
    {
        try { return ReadIcons(node); }
        catch (ObjectDisposedException) { return default; }
    }

    private static IntentView ReadIcons(NCreature? node)
    {
        if (node?.IntentContainer is not { } box || !box.IsVisibleInTree() || box.Modulate.A < .1f)
            return default;
        var visible = new List<(IntentType, string?)>();
        foreach (var icon in box.GetChildren().OfType<NIntent>())
        {
            if (!icon.IsVisibleInTree() || icon.Modulate.A < .1f ||
                WillCards.Part<AbstractIntent>(icon, "_intent") is not { } intent) continue;
            var label = WillCards.Part<MegaRichTextLabel>(icon, "_valueLabel");
            visible.Add((intent.IntentType, label?.IsVisibleInTree() == true ? label.GetParsedText() : null));
        }
        return Pack(visible);
    }

    internal string Describe(bool zh)
    {
        if (Icons == 0) return zh ? "意图未知" : "Unknown intent";
        int mask = Icons;
        string? amount = Amount;
        return string.Join(" · ", IconsByBit.Where((_, i) => (mask & (1 << i)) != 0)
            .Select(i => (zh ? i.Zh : i.En) +
                (i.Type is IntentType.Attack or IntentType.DeathBlow && amount is not null ? " " + amount : "")));
    }
}

internal readonly record struct ClimberView(int Hp, int MaxHp, int Block, int Energy);
