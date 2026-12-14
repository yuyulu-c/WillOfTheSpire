namespace WillOfTheSpire.Rules;

internal enum DrillCard { Rage, Wall, Prepare }

// This independent training deck is not a Player's deck and consumes no game RNG.
internal sealed class TurnDeck
{
    private readonly Random random;
    private readonly List<DrillCard> draw = [];
    private readonly List<DrillCard> hand = [];
    private readonly List<DrillCard> discard = [];
    private int bonus;

    public TurnDeck(Random random)
    {
        this.random = random;
        for (int i = 0; i < 5; ++i)
        {
            discard.Add(DrillCard.Rage);
            discard.Add(DrillCard.Wall);
        }
        discard.Add(DrillCard.Prepare);
    }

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
        while (hand.Count < 5)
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

    public bool CanPlay(int slot, bool validTarget) =>
        Active && Energy > 0 && slot >= 0 && slot < hand.Count &&
        (hand[slot] == DrillCard.Prepare || validTarget);

    public bool TryPlay(int slot, bool validTarget, out DrillCard card)
    {
        card = default;
        if (!CanPlay(slot, validTarget)) return false;
        card = hand[slot];
        hand.RemoveAt(slot);
        Energy--;
        if (card == DrillCard.Prepare)
        {
            ExhaustCount++;
            bonus += 2;
        }
        else discard.Add(card);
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
        Active = false;
        Energy = 0;
        discard.AddRange(hand);
        hand.Clear();
    }
}
