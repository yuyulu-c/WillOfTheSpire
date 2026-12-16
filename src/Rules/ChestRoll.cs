using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using Move = MegaCrit.Sts2.Core.Entities.TreasureRelicPicking.RelicPickingFightMove;

namespace WillOfTheSpire.Rules;

// One actual relic and one real climber. No synthetic Player or extra relic roll.
internal sealed class ChestRoll
{
    private static readonly Func<Move, Move, Move> Loser = AccessTools
        .Method(typeof(RelicPickingResult), "GetLosingMove").CreateDelegate<Func<Move, Move, Move>>();
    private static readonly Move[] Moves = Enum.GetValues<Move>();
    public static int Price(RelicRarity rarity) => rarity switch
    {
        RelicRarity.Common => 40,
        RelicRarity.Uncommon => 65,
        RelicRarity.Rare => 95,
        _ => 0
    };

    private readonly int price;
    private bool? will, climber;
    private bool awarded;
    public bool Resolved { get; private set; }
    public bool WillWon { get; private set; }
    public bool GiveToClimber => Resolved && !WillWon && climber == true;
    public bool WaitingOnWill => will is null;
    public bool ClimberVoted => climber.HasValue;
    public Move? WillMove { get; private set; }
    public Move? ClimberMove { get; private set; }

    public ChestRoll(RelicRarity rarity)
    {
        price = Price(rarity);
        if (price == 0) throw new ArgumentException("Not a normal chest relic.");
    }

    public bool Vote(bool isWill, bool take)
    {
        if (isWill ? will.HasValue : climber.HasValue) return false;
        if (isWill) will = take;
        else climber = take;
        return true;
    }

    public bool Resolve(Random random)
    {
        if (Resolved || !will.HasValue || !climber.HasValue) return false;
        if (will.Value && climber.Value)
        {
            // Skip tied rolls by sampling the second move from the other two.
            int a = random.Next(Moves.Length);
            int b = (a + 1 + random.Next(Moves.Length - 1)) % Moves.Length;
            WillMove = Moves[a];
            ClimberMove = Moves[b];
            WillWon = Loser(Moves[a], Moves[b]) == Moves[b];
        }
        else WillWon = will.Value;
        Resolved = true;
        return true;
    }

    internal int Confirm(bool deliveredToPlayer)
    {
        if (!Resolved || awarded) return 0;
        awarded = true;
        return WillWon && !deliveredToPlayer ? price : 0;
    }
}
