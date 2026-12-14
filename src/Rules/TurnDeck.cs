namespace WillOfTheSpire.Rules;

internal enum DrillCard
{
    Rage, Wall, Prepare,
    Stamp, Brake, Charge,
    Awaken, Curl, Dream,
    Surge, Seal, Vent
}

internal readonly record struct CardEffect(int TemporaryStrength = 0, int Block = 0,
    int Vulnerable = 0, int Weak = 0, int Strength = 0, bool BreakGuard = false);

// This independent training deck is not a Player's deck and consumes no game RNG.
internal sealed class TurnDeck
{
    private readonly Random random;
    private readonly List<DrillCard> draw = [];
    private readonly List<DrillCard> hand = [];
    private readonly List<DrillCard> discard = [];
    private int bonus;

    public TurnDeck(Random random, Avatar? form = null)
    {
        this.random = random;
        Form = form;
        var (attack, skill, signature) = form switch
        {
            null => (DrillCard.Rage, DrillCard.Wall, DrillCard.Prepare),
            Avatar.CeremonialBeast => (DrillCard.Stamp, DrillCard.Brake, DrillCard.Charge),
            Avatar.LagavulinMatriarch => (DrillCard.Awaken, DrillCard.Curl, DrillCard.Dream),
            Avatar.WaterfallGiant => (DrillCard.Surge, DrillCard.Seal, DrillCard.Vent),
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };
        for (int i = 0; i < 5; ++i)
        {
            discard.Add(attack);
            discard.Add(skill);
        }
        discard.Add(signature);
    }

    public Avatar? Form { get; }
    public int Pressure { get; private set; }
    public int Attacks { get; private set; }
    public int Skills { get; private set; }
    private int bonusDraw;

    public IReadOnlyList<DrillCard> Hand => hand;
    public int Energy { get; private set; }
    public int DrawCount => draw.Count;
    public int DiscardCount => discard.Count;
    public int ExhaustCount { get; private set; }
    public bool Active { get; private set; }
    public int Round { get; private set; }
    public double Remaining { get; private set; }

    public bool Begin()
    {
        if (Active) return false;
        Active = true;
        Round++;
        Remaining = 60;
        Energy = 3 + bonus;
        bonus = 0;
        Attacks = Skills = 0;
        int count = Math.Min(10, 5 + bonusDraw);
        bonusDraw = 0;
        while (hand.Count < count)
        {
            if (draw.Count == 0)
            {
                if (discard.Count == 0) break;
                var refill = discard.ToArray();
                random.Shuffle(refill);
                draw.AddRange(refill);
                discard.Clear();
            }
            hand.Add(draw[^1]);
            draw.RemoveAt(draw.Count - 1);
        }
        return true;
    }

    internal static int Cost(DrillCard card) => card is DrillCard.Dream or DrillCard.Vent ? 0 : 1;

    public bool CanPlay(int slot, bool validTarget) =>
        Active && slot >= 0 && slot < hand.Count && Energy >= Cost(hand[slot]) &&
        (hand[slot] is DrillCard.Prepare or DrillCard.Dream || validTarget) &&
        (hand[slot] != DrillCard.Dream || hand.Contains(DrillCard.Awaken));

    public bool HasPlay => Enumerable.Range(0, hand.Count).Any(i => CanPlay(i, true));

    public bool TryPlay(int slot, bool validTarget, out DrillCard card) =>
        TryResolve(slot, validTarget, out card, out _);

    public bool TryResolve(int slot, bool validTarget, out DrillCard card, out CardEffect effect)
    {
        card = default;
        effect = default;
        if (!CanPlay(slot, validTarget)) return false;
        card = hand[slot];
        hand.RemoveAt(slot);
        Energy -= Cost(card);
        if (card is DrillCard.Prepare or DrillCard.Charge or DrillCard.Dream or DrillCard.Vent)
            ExhaustCount++;
        else discard.Add(card);

        if (card is DrillCard.Rage or DrillCard.Stamp or DrillCard.Charge or DrillCard.Awaken or DrillCard.Surge)
            Attacks++;
        else Skills++;

        effect = card switch
        {
            DrillCard.Rage => new(Strength: 1, Vulnerable: 1),
            DrillCard.Wall => new(Block: 10, Weak: 2),
            DrillCard.Stamp => new(TemporaryStrength: 2, Vulnerable: 1),
            DrillCard.Brake => new(Block: 7, Weak: 1),
            DrillCard.Charge => new(TemporaryStrength: 3, BreakGuard: true),
            DrillCard.Awaken => new(TemporaryStrength: 3, Vulnerable: 1),
            DrillCard.Curl => new(Block: 8, Weak: 1),
            DrillCard.Surge => new(TemporaryStrength: 1 + Pressure, Vulnerable: 1),
            DrillCard.Seal => new(Block: 6, Weak: 1),
            DrillCard.Vent => new(Block: 4 + 3 * Pressure),
            _ => default
        };
        if (Form == Avatar.CeremonialBeast && Attacks == 2 &&
            card is DrillCard.Stamp or DrillCard.Charge)
            effect = effect with { TemporaryStrength = effect.TemporaryStrength + 2,
                Vulnerable = effect.Vulnerable + 1 };
        if (card == DrillCard.Seal) Pressure++;
        if (card is DrillCard.Surge or DrillCard.Vent) Pressure = 0;
        if (card == DrillCard.Prepare) bonus += 2;
        if (card == DrillCard.Dream)
        {
            hand.Remove(DrillCard.Awaken);
            ExhaustCount++;
            bonusDraw += 2;
        }
        return true;
    }

    public void Tick(double seconds)
    {
        if (!Active || !double.IsFinite(seconds) || seconds <= 0) return;
        Remaining = Math.Max(0, Remaining - seconds);
        if (Remaining == 0) End();
    }

    public void End()
    {
        if (!Active) return;
        if (Form == Avatar.LagavulinMatriarch && Skills > 0 && Attacks == 0)
        {
            bonus++;
            bonusDraw++;
        }
        Active = false;
        Energy = 0;
        discard.AddRange(hand);
        hand.Clear();
    }
}
