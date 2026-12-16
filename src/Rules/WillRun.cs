using MegaCrit.Sts2.Core.Rooms;

namespace WillOfTheSpire.Rules;

internal enum WillRelic : byte { Quill, Ember, Hourglass }
internal enum Brew : byte { Fury, Guard, Might }
internal enum Visit : byte { Victory, Merchant, Rest }

internal sealed record Spoils(DrillCard[] Choices, int Gold, WillRelic? Relic);

internal sealed record WillSnapshot(Region Region, Avatar Avatar, bool Revealed, DrillCard[] Deck,
    WillRelic[] Relics, Brew[] Potions, int Gold, bool Prepared, int Seed, int Rolls);

internal sealed class WillRun
{
    private readonly List<DrillCard> deck;
    private readonly int seed;
    private readonly Random seeds;
    private int rolls;

    public WillRun(Avatar? form, Random random) : this(form, random.Next()) { }

    private WillRun(Avatar? form, int seed)
    {
        Form = form;
        deck = [.. TurnDeck.Starter(form)];
        this.seed = seed;
        seeds = new Random(seed);
    }

    // Each encounter or roll owns a stream. Never serialize framework RNG internals
    // or advance the climber's RNG to re-create a Will decision.
    internal Random NextRoll()
    {
        rolls++;
        return new Random(seeds.Next());
    }

    internal WillSnapshot Capture()
    {
        if (pending is not null || RegionPlayed is not Region region || Form is not Avatar avatar)
            throw new InvalidOperationException("Unsettled chapter or reward.");
        return new(region, avatar, Revealed, [.. deck], [.. relics], [.. potions], Gold, prepared, seed, rolls);
    }

    internal static WillRun Restore(WillSnapshot saved)
    {
        if (!Enum.IsDefined(saved.Region) || !Enum.IsDefined(saved.Avatar) ||
            saved.Seed < 0 || saved.Rolls is < 0 or > 100_000 || saved.Gold is < 0 or > 1_000_000 ||
            saved.Deck is not { Length: > 0 and <= 255 } || saved.Deck.Any(c => !Enum.IsDefined(c.Base())) ||
            saved.Potions is not { Length: <= 3 } || saved.Potions.Any(p => !Enum.IsDefined(p)) ||
            saved.Relics is not { Length: <= 255 } || saved.Relics.Any(r => !Enum.IsDefined(r)))
            throw new InvalidDataException("Invalid Will inventory.");
        var basis = Chapter.BuildDeck(saved.Region, saved.Avatar, []);
        var kit = AvatarKit.For(saved.Avatar);
        if (saved.Deck.Length < basis.Count ||
            !saved.Deck.Take(basis.Count).Select(c => c.Base()).SequenceEqual(TurnDeck.Starter(saved.Avatar)) ||
            saved.Deck.Any(c => AvatarKit.Basic(c) && c.Base() != kit.Attack && c.Base() != kit.Skill))
            throw new InvalidDataException("Incompatible starter deck.");

        var run = new WillRun(saved.Avatar, saved.Seed)
        {
            RegionPlayed = saved.Region, Revealed = saved.Revealed, Gold = saved.Gold,
            prepared = saved.Prepared, rolls = saved.Rolls
        };
        run.deck.Clear();
        run.deck.AddRange(saved.Deck);
        run.relics.AddRange(saved.Relics);
        run.potions.AddRange(saved.Potions);
        for (int i = 0; i < saved.Rolls; i++) run.seeds.Next();
        return run;
    }
    private readonly List<WillRelic> relics = [];
    private Spoils? pending;
    private bool prepared;
    private readonly List<Brew> potions = [];
    public IReadOnlyList<Brew> Potions => potions;
    public Avatar? Form { get; private set; }
    public int Gold { get; private set; } = 99;
    public IReadOnlyList<DrillCard> Deck => deck;
    public IReadOnlyList<WillRelic> Relics => relics;
    public bool Revealed { get; private set; }
    public Avatar? Reveal()
    {
        if (RegionPlayed is null || Revealed) return null;
        Revealed = true;
        return Form;
    }
    public Region? RegionPlayed { get; private set; }

    public void Advance(Region region, Avatar[] bosses, Avatar avatar, int[] selected)
    {
        bool follows = RegionPlayed switch
        {
            null => region is Region.Overgrowth or Region.Underdocks,
            Region.Overgrowth or Region.Underdocks => region == Region.Hive,
            Region.Hive => region == Region.Glory,
            _ => false
        };
        if (!follows || pending is not null || !Chapter.Candidates(region, bosses).Contains(avatar))
            throw new ArgumentException("Invalid chapter transition.");
        var next = AvatarKit.For(avatar).Inherit(region, Form, deck, selected);
        deck.Clear();
        deck.AddRange(next);
        Form = avatar;
        RegionPlayed = region;
        Revealed = false;
        Gold += 20;
    }

    public TurnDeck StartCombat()
    {
        var extra = prepared ? 1 : 0;
        prepared = false;
        return new(NextRoll(), Form, deck,
            relics.Count(r => r == WillRelic.Ember) + extra, relics.Count(r => r == WillRelic.Quill),
            relics.Count(r => r == WillRelic.Hourglass));
    }

    public int Settle(ChestRoll chest, bool deliveredToPlayer)
    {
        int gain = chest.Confirm(deliveredToPlayer);
        Gold += gain;
        return gain;
    }

    public bool Drink(int slot, bool legalMonster, out CardEffect effect)
    {
        effect = default;
        if (!legalMonster || slot < 0 || slot >= potions.Count) return false;
        effect = potions[slot] switch
        {
            Brew.Fury => new(TemporaryStrength: 4),
            Brew.Guard => new(Block: 12),
            Brew.Might => new(Strength: 1),
            _ => throw new InvalidOperationException()
        };
        potions.RemoveAt(slot);
        return true;
    }

    private Brew NextBrew() => NextRoll().GetItems(Enum.GetValues<Brew>(), 1)[0];

    private static readonly DrillCard[] Pool =
        [DrillCard.Rage, DrillCard.Horn, DrillCard.Cornered, DrillCard.Wall, DrillCard.Prepare,
            DrillCard.Tactics, DrillCard.Legacy, DrillCard.Reprieve, DrillCard.Brambles, DrillCard.LastStand,
            DrillCard.Sacrifice, DrillCard.Defiance];

    private WillRelic RollRelic()
    {
        var all = Enum.GetValues<WillRelic>();
        var missing = all.Except(relics).ToArray();
        var choices = missing.Length == 0 ? all : missing;
        return choices[NextRoll().Next(choices.Length)];
    }

    public sealed class Stop
    {
        internal const int Potion = 5, Forge = 6, Power = 7;
        public const int BrewPrice = 35, ForgePrice = 60, PowerPrice = 85;
        private readonly WillRun run;
        public byte Sold { get; private set; }
        public Visit Kind { get; }
        public DrillCard[] Choices { get; }
        public WillRelic? Stock { get; }
        public Brew? Bottle { get; }
        public bool Done { get; private set; }
        public int Limit => Kind == Visit.Rest ? 45 : 90;
        public ushort Available => (ushort)Enumerable.Range(0, Power + 1)
            .Where(CanTake).Sum(i => 1 << i);

        public Stop(WillRun owner, Visit kind)
        {
            run = owner;
            Kind = kind;
            var cards = Pool.ToArray();
            owner.Shuffle(cards);
            if (kind == Visit.Rest) Choices = cards[..2];
            else if (kind == Visit.Merchant)
            {
                Choices = [.. cards.Where(TurnDeck.IsAttack).Take(2),
                    .. cards.Where(c => !TurnDeck.IsAttack(c) && c != DrillCard.Legacy).Take(2)];
                Bottle = owner.NextBrew();
                Stock = owner.RollRelic();
            }
            else throw new ArgumentOutOfRangeException(nameof(kind));
        }

        public static int Price(DrillCard? card) => card switch
        {
            null => 120,
            DrillCard.Horn or DrillCard.Cornered or DrillCard.Reprieve or DrillCard.Brambles or DrillCard.LastStand or DrillCard.Sacrifice => 65,
            DrillCard.Legacy or DrillCard.Defiance => PowerPrice,
            _ => 45
        };

        private int Cost(int i) => Kind == Visit.Rest ? 0 : i switch
        {
            Potion => BrewPrice,
            Forge => ForgePrice,
            Power => PowerPrice,
            _ => Price(i == Choices.Length ? null : Choices[i])
        };

        private bool CanTake(int slot)
        {
            if (Done || slot < 0 || slot > Power || (Sold & (1 << slot)) != 0) return false;
            bool valid = slot switch
            {
                Potion => run.Potions.Count < 3,
                Forge => run.Deck.Any(c => !c.Upgraded()),
                Power => Kind == Visit.Merchant,
                _ => slot <= Choices.Length
            };
            return valid && Cost(slot) <= run.Gold;
        }

        public bool Take(int? slot, int deckIndex = -1)
        {
            if (Done) return false;
            if (slot is not int i) { Done = true; return true; }
            if (!CanTake(i)) return false;
            if (i == Forge && (deckIndex < 0 || deckIndex >= run.deck.Count || run.deck[deckIndex].Upgraded()))
                return false;
            Sold |= (byte)(1 << i);
            run.Gold -= Cost(i);
            if (i == Forge) run.deck[deckIndex] = run.deck[deckIndex].Plus();
            else if (i == Potion) run.potions.Add(Bottle ?? run.NextBrew());
            else if (i == Power) run.deck.Add(DrillCard.Legacy);
            else if (i < Choices.Length) run.deck.Add(Choices[i]);
            else if (Stock is WillRelic relic) run.relics.Add(relic);
            else run.prepared = true;
            Done = Kind == Visit.Rest;
            return true;
        }
    }

    private void Shuffle(DrillCard[] cards) => NextRoll().Shuffle(cards);

    // Balancing values for drills only. Never call the climber's RNG or reward commands.
    public Spoils Victory(RoomType room)
    {
        if (pending is not null) throw new InvalidOperationException("Unfinished Will reward.");
        int gain = room switch { RoomType.Elite => 0, RoomType.Boss => 40, _ => 15 };
        Gold += gain;
        WillRelic? relic = null;
        if (room == RoomType.Elite)
        {
            relic = RollRelic();
            relics.Add(relic.Value);
        }
        var cards = Pool.ToArray();
        Shuffle(cards);
        return pending = new(cards[..3], gain, relic);
    }

    public bool Finish(Spoils offer, int? slot)
    {
        if (!ReferenceEquals(pending, offer)) return false;
        if (slot is int i)
        {
            if (i < 0 || i >= offer.Choices.Length) return false;
            deck.Add(offer.Choices[i]);
        }
        pending = null;
        return true;
    }
}
