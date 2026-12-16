namespace WillOfTheSpire.Rules;

internal enum Tactic { Press, Trim, Plan, Dispatch }

internal enum DrillCard : byte
{
    Rage, Wall, Prepare,
    Stamp, Brake, Charge,
    Awaken, Curl, Dream,
    Surge, Seal, Vent,
    Horn, Cornered, Tactics, Legacy,
    Chorus, Substitute, Enlist, Peel, Glide, Shed, Hum, Float, Ebb,
    Clause, Errata, Sign, Hunger, Sand, Sink, Claw, Armor, Swap,
    Order, Honor, Edict, Overload, Grow, Revert, Etch, Delay, Swing,
    Reprieve, Brambles, LastStand, Sacrifice, Defiance
}

// The high bit belongs to this copy, not the card definition. It travels through
// every pile and packet without using global, name-based upgrade state.
internal static class CardLevel
{
    public static DrillCard Base(this DrillCard card) => (DrillCard)((byte)card & 127);
    public static bool Upgraded(this DrillCard card) => ((byte)card & 128) != 0;
    public static DrillCard Plus(this DrillCard card) => (DrillCard)((byte)card | 128);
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
    private readonly List<DrillCard> exhaust = [];
    private readonly int firstEnergy;
    private readonly int firstDraw;
    private readonly int secondEnergy;
    private int bonus;
    private bool canPayEight, canPayTwelve, canProtect = true;
    public void RefreshTargets(IEnumerable<(int Hp, bool Primary, bool Protected)> targets)
    {
        var field = targets.ToArray();
        int primaries = field.Count(t => t.Primary);
        bool CanPay(int cost) => field.Length > 1 && field.Any(t =>
            t.Hp > cost || primaries > (t.Primary ? 1 : 0));
        canPayEight = CanPay(8);
        canPayTwelve = CanPay(12);
        canProtect = field.Any(t => !t.Protected);
    }
    internal static int BloodPrice(DrillCard card) => card.Upgraded() ? 12 : 8;
    internal static int BloodBonus(DrillCard card, int lost) => Math.Clamp(lost, 0, BloodPrice(card)) / 2;
    public bool LastStandAllowed { get; private set; }
    public void RefreshField(int alive, bool bossEncounter) => LastStandAllowed = alive == 1 && !bossEncounter;
    public bool SummonAllowed { get; set; }
    public ushort KeepOptions { get; private set; }
    public ushort Retained { get; private set; }

    internal static Tactic Recipe(Avatar? form) => form switch
    {
        Avatar.Vantom or Avatar.KnowledgeDemon or Avatar.TheInsatiable => Tactic.Trim,
        Avatar.LagavulinMatriarch or Avatar.WaterfallGiant or Avatar.Aeonglass => Tactic.Plan,
        Avatar.TheKin or Avatar.SoulFysh or Avatar.TestSubject => Tactic.Dispatch,
        _ => Tactic.Press
    };

    public bool Keep(int slot)
    {
        if (!Active || KeepOptions == 0) return false;
        if (slot != byte.MaxValue)
        {
            if (slot < 0 || slot >= hand.Count || (KeepOptions & (1 << slot)) == 0) return false;
            Retained |= (ushort)(1 << slot);
        }
        KeepOptions = 0;
        Shuffled = false;
        return true;
    }

    public bool Discount { get; private set; }
    private bool firstExhaust, firstBasic, firstDeath;
    public void MonsterDied()
    {
        if (Form == Avatar.TheKin && !firstDeath && Round > 0) bonus++;
        firstDeath = true;
    }
    public int ActiveLegacies { get; private set; }
    private bool triggeredDeath;
    public bool TriggerLegacy()
    {
        if (ActiveLegacies == 0 || triggeredDeath || Round == 0) return false;
        triggeredDeath = true;
        return true;
    }

    public TurnDeck(Random random, Avatar? form = null) : this(random, form, Starter(form), 0, 0) { }

    internal TurnDeck(Random random, Avatar? form, IEnumerable<DrillCard> permanent,
        int firstEnergy, int firstDraw, int secondEnergy = 0)
    {
        this.random = random;
        Form = form;
        this.firstEnergy = firstEnergy;
        this.firstDraw = firstDraw;
        this.secondEnergy = secondEnergy;
        discard.AddRange(permanent);
    }

    internal static DrillCard[] Starter(Avatar? form)
    {
        if (form is Avatar id)
        {
            if (!Enum.IsDefined(id)) throw new ArgumentOutOfRangeException(nameof(form));
            var kit = AvatarKit.For(id);
            int attacks = id >= Avatar.Queen ? 3 : id >= Avatar.KnowledgeDemon ? 4 : 5;
            int skills = id >= Avatar.KnowledgeDemon ? 4 : 5;
            return [.. Enumerable.Repeat(kit.Attack, attacks), .. Enumerable.Repeat(kit.Skill, skills), kit.Special];
        }
        return [.. Enumerable.Repeat(new[] { DrillCard.Rage, DrillCard.Wall }, 5).SelectMany(pair => pair), DrillCard.Prepare];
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
    public int ExhaustCount => exhaust.Count;
    public bool Shuffled { get; private set; }
    public DrillCard[] DrawView() => draw.Order().ToArray();
    public DrillCard[] DiscardView() => discard.ToArray();
    public DrillCard[] ExhaustView() => exhaust.ToArray();
    public bool Active { get; private set; }
    public int Round { get; private set; }
    public double Remaining { get; private set; }

    public bool Begin()
    {
        if (Active) return false;
        Active = true;
        Round++;
        Remaining = 60;
        Energy = 3 + bonus + (Round switch { 1 => firstEnergy, 2 => secondEnergy, _ => 0 });
        bonus = 0;
        Attacks = Skills = 0;
        triggeredDeath = firstExhaust = firstBasic = firstDeath = Discount = false;
        Shuffled = false;
        Draw(5 + bonusDraw + (Round == 1 ? firstDraw : 0));
        bonusDraw = 0;
        return true;
    }

    private void Draw(int count)
    {
        while (count-- > 0 && hand.Count < 10)
        {
            if (draw.Count == 0)
            {
                if (discard.Count == 0) break;
                Shuffled = Round > 1 || hand.Count > 0;
                var refill = discard.ToArray();
                random.Shuffle(refill);
                draw.AddRange(refill);
                discard.Clear();
            }
            hand.Add(draw[^1]);
            draw.RemoveAt(draw.Count - 1);
        }
    }

    internal static int Cost(DrillCard card) => card.Base() switch
    {
        DrillCard.Dream or DrillCard.Vent => 0,
        DrillCard.Horn or DrillCard.Edict => 2,
        DrillCard.Enlist or DrillCard.Sign => card.Upgraded() ? 1 : 2,
        DrillCard.Legacy or DrillCard.Defiance => card.Upgraded() ? 1 : 2,
        _ => 1
    };

    internal static bool IsAttack(DrillCard card) => card.Base() is DrillCard.Rage or DrillCard.Stamp
        or DrillCard.Charge or DrillCard.Awaken or DrillCard.Surge or DrillCard.Horn or DrillCard.Cornered
        or DrillCard.Chorus or DrillCard.Peel or DrillCard.Hum or DrillCard.Clause or DrillCard.Hunger
        or DrillCard.Claw or DrillCard.Order or DrillCard.Edict or DrillCard.Overload or DrillCard.Etch or DrillCard.LastStand or DrillCard.Sacrifice;
    internal static bool IsSkill(DrillCard card) => !IsAttack(card) &&
        card.Base() is not (DrillCard.Legacy or DrillCard.Enlist);
    internal static bool TwoTargets(DrillCard card) => card.Base() is DrillCard.Chorus or DrillCard.Substitute or DrillCard.Swap or DrillCard.Sacrifice;
    internal static bool BurnChoice(DrillCard card) => card.Base() is DrillCard.Shed or DrillCard.Dream or
        DrillCard.Errata or DrillCard.Hunger or DrillCard.Sink or DrillCard.Revert;
    internal static bool ValidPayment(DrillCard card, DrillCard cost, Avatar? form = null) => card.Base() switch
    {
        DrillCard.Tactics => Recipe(form) == Tactic.Trim,
        DrillCard.Dream => IsAttack(cost),
        DrillCard.Shed or DrillCard.Errata => AvatarKit.Basic(cost),
        _ => BurnChoice(card)
    };
    public int CostNow(DrillCard card) => Math.Max(0, Cost(card) - (Discount && IsSkill(card) ? 1 : 0));
    internal static bool Exhausts(DrillCard card) => card.Base() is DrillCard.Prepare or DrillCard.Charge
        or DrillCard.Dream or DrillCard.Vent or DrillCard.Shed or DrillCard.Ebb or DrillCard.Sign or
        DrillCard.Sand or DrillCard.Sink or DrillCard.Edict or DrillCard.Revert or DrillCard.Swing or DrillCard.Enlist or DrillCard.LastStand or
        DrillCard.Sacrifice or DrillCard.Defiance;
    internal static bool NeedsTarget(DrillCard card) => card.Base() is not
        (DrillCard.Prepare or DrillCard.Dream or DrillCard.Tactics or DrillCard.Horn or DrillCard.Legacy or DrillCard.Enlist);

    internal static int MissingQuarters(int hp, int maxHp) => maxHp <= 0 ? 0 :
        (int)(4L * Math.Clamp(maxHp - hp, 0, maxHp) / maxHp);

    public bool CanPlay(int slot, bool validTarget) =>
        Active && KeepOptions == 0 && slot >= 0 && slot < hand.Count && Energy >= CostNow(hand[slot]) &&
        (hand[slot].Base() != DrillCard.Sacrifice || (hand[slot].Upgraded() ? canPayTwelve : canPayEight)) &&
        (hand[slot].Base() != DrillCard.Defiance || canProtect) &&
        (hand[slot].Base() != DrillCard.LastStand || LastStandAllowed) &&
        (hand[slot].Base() != DrillCard.Enlist || SummonAllowed) &&
        (hand[slot].Base() != DrillCard.Shed || hand.Any(AvatarKit.Basic)) &&
        (!NeedsTarget(hand[slot]) || validTarget) &&
        (hand[slot].Base() != DrillCard.Dream || hand.Any(IsAttack));

    public bool HasPlay => KeepOptions != 0 || Enumerable.Range(0, hand.Count).Any(i => CanPlay(i, true));

    public bool TryPlay(int slot, bool validTarget, out DrillCard card) =>
        TryResolve(slot, validTarget, out card, out _);

    public bool TryResolve(int slot, bool validTarget, out DrillCard card, out CardEffect effect,
        int hp = 0, int maxHp = 0, int payment = -1, int second = -1, bool alone = false)
    {
        card = default;
        effect = default;
        if (!CanPlay(slot, validTarget)) return false;
        card = hand[slot];
        var id = card.Base();
        int plus = card.Upgraded() ? 1 : 0;
        if (id == DrillCard.Sacrifice && alone) return false;
        if (id == DrillCard.Dream && payment == -1) payment = hand.FindIndex(IsAttack);
        if (payment < -1 || second < -1 || (id == DrillCard.Shed && payment < 0)) return false;
        if (payment >= 0 && (payment == slot || payment >= hand.Count || !ValidPayment(card, hand[payment], Form))) return false;
        if (second >= 0 && (id != DrillCard.Sink || payment < 0 || second == slot || second == payment ||
            second >= hand.Count)) return false;
        if (Exhausts(card)) exhaust.Add(card);
        if (payment >= 0) exhaust.Add(hand[payment]);
        if (second >= 0) exhaust.Add(hand[second]);
        foreach (int i in new[] { payment, second, slot }.Where(i => i >= 0).OrderDescending())
        {
            // Retention follows the exact copy when other cards leave the hand.
            int lower = (1 << i) - 1;
            Retained = (ushort)((Retained & lower) | ((Retained >> 1) & ~lower));
            hand.RemoveAt(i);
        }
        Energy -= CostNow(card);
        if (IsSkill(card)) Discount = false;
        Shuffled = false;
        if (id == DrillCard.Legacy) ActiveLegacies++;
        else if (id != DrillCard.Tactics && !Exhausts(card)) discard.Add(card);

        if (IsAttack(card)) Attacks++;
        else if (IsSkill(card)) Skills++;

        int paid = second >= 0 ? 2 : payment >= 0 ? 1 : 0;
        effect = id switch
        {
            DrillCard.Chorus => new(2 + plus, Vulnerable: alone ? 1 : 0),
            DrillCard.Substitute => new(Block: (alone ? 4 : 8) + plus * 3),
            DrillCard.Peel => new(2 + plus, Vulnerable: 1),
            DrillCard.Glide => new(Block: 5 + 3 * plus, Weak: 1),
            DrillCard.Hum => new(1 + plus, Vulnerable: 1),
            DrillCard.Float => new(Block: 6 + 3 * plus, Weak: 1),
            DrillCard.Ebb => new(Block: 10 + 4 * plus),
            DrillCard.Clause or DrillCard.Claw or DrillCard.Etch => new(3 + plus, Vulnerable: 1),
            DrillCard.Errata => new(Block: 8 + 3 * plus),
            DrillCard.Hunger => new(2 + plus + 2 * paid),
            DrillCard.Sand or DrillCard.Armor or DrillCard.Grow => new(Block: 9 + 3 * plus, Weak: 1),
            DrillCard.Sink => new(Block: 4 + 4 * paid + 3 * plus),
            DrillCard.Swap when alone => new(Block: 6 + 3 * plus, Vulnerable: 1),
            DrillCard.LastStand => new(4 + 2 * plus, Vulnerable: 1),
            DrillCard.Order => new(4 + plus, Vulnerable: 1),
            DrillCard.Honor => new(Block: 10 + 3 * plus, Weak: 1),
            DrillCard.Edict => new(4 + plus),
            DrillCard.Overload => new(3 + plus),
            DrillCard.Revert or DrillCard.Swing => new(Block: 6 + 3 * plus),
            DrillCard.Delay => new(Block: 11 + 3 * plus, Weak: 1),
            DrillCard.Horn => new(TemporaryStrength: 2 + plus, BreakGuard: true),
            DrillCard.Cornered => new(TemporaryStrength: 1 + plus + MissingQuarters(hp, maxHp), Vulnerable: 1),
            DrillCard.Rage => new(Strength: 1 + plus, Vulnerable: 1),
            DrillCard.Wall => new(Block: 10 + 4 * plus, Weak: 2),
            DrillCard.Stamp => new(TemporaryStrength: 2 + plus, Vulnerable: 1),
            DrillCard.Brake => new(Block: 7 + 3 * plus, Weak: 1),
            DrillCard.Charge => new(TemporaryStrength: 3 + plus, BreakGuard: true),
            DrillCard.Awaken => new(TemporaryStrength: 3 + plus, Vulnerable: 1),
            DrillCard.Curl => new(Block: 8 + 3 * plus, Weak: 1),
            DrillCard.Surge => new(TemporaryStrength: 1 + plus + Pressure, Vulnerable: 1),
            DrillCard.Seal => new(Block: 6 + 3 * plus, Weak: 1),
            DrillCard.Vent => new(Block: 4 + 3 * plus + 3 * Pressure),
            _ => default
        };
        if (Form == Avatar.CeremonialBeast && Attacks == 2 && IsAttack(card))
            effect = effect with { TemporaryStrength = effect.TemporaryStrength + 2,
                Vulnerable = effect.Vulnerable + 1 };
        if (id == DrillCard.Seal) Pressure++;
        if (id is DrillCard.Surge or DrillCard.Vent) Pressure = 0;
        if (id == DrillCard.Prepare) bonus += 2 + plus;
        if (id == DrillCard.Tactics)
        {
            switch (Recipe(Form))
            {
                case Tactic.Plan:
                    Draw(1 + plus);
                    bonusDraw += 2;
                    break;
                case Tactic.Trim:
                    Draw(2 + plus + paid);
                    break;
                case Tactic.Dispatch:
                    int before = hand.Count;
                    Draw(2 + plus);
                    KeepOptions = (ushort)((1 << hand.Count) - (1 << before));
                    break;
                default:
                    Draw(2 + plus + (Attacks > 0 ? 1 : 0));
                    break;
            }
            // The resolving card cannot be shuffled back into its own draw.
            discard.Add(card);
        }
        if (id == DrillCard.Dream) bonusDraw += 2 + plus;
        if (id == DrillCard.Errata && paid > 0) Draw(1);
        if (paid > 0 || Exhausts(card))
        {
            if (Form == Avatar.KnowledgeDemon && !firstExhaust) Discount = true;
            firstExhaust = true;
            if (Form == Avatar.TheInsatiable && !firstBasic &&
                exhaust.TakeLast(paid + (Exhausts(card) ? 1 : 0)).Any(AvatarKit.Basic))
            {
                firstBasic = true;
                Draw(1);
            }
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
        discard.AddRange(hand.Where((_, i) => (Retained & (1 << i)) == 0));
        for (int i = hand.Count - 1; i >= 0; --i)
            if ((Retained & (1 << i)) == 0) hand.RemoveAt(i);
        Retained = KeepOptions = 0;
    }
}
