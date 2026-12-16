using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

namespace WillOfTheSpire.Duel;

// Deliberately accepts only the same packet the remote Will could see. No game state, RNG,
// climber hand or unrevealed draw order is available to the replacement controller.
internal static class WillPilot
{
    private static int Value(DrillCard card) => (card.Base() switch
    {
        Legacy or Enlist => 9,
        Defiance or Edict or Swing or Sign or Dream or Ebb or Revert or Charge or Vent or Shed or Sink or Swap => 8,
        Tactics or Horn or Prepare or Brambles or LastStand => 6,
        _ => AvatarKit.Basic(card) ? 2 : 4
    }) + (card.Upgraded() ? 2 : 0);

    public static DuelMessage Decide(DuelMessage view, byte[]? marked = null)
    {
        DuelMessage Answer(DuelKind kind, int slot = 0, int target = 0, int extra = 0, int payment = 0) =>
            new() { Kind = kind, Step = view.Step, Slot = (byte)slot, Target = (byte)target,
                Extra = (byte)extra, Payment = (byte)payment };
        bool Available(int i) => (view.Playable & (1 << i)) != 0;
        switch (view.Kind)
        {
            case DuelKind.Avatars:
                return Answer(DuelKind.Pick, Random.Shared.Next(view.Options!.Length));
            case DuelKind.Carry:
                var keep = marked ?? Enumerable.Range(0, view.Draw!.Length)
                    .OrderByDescending(i => Value(view.Draw[i])).Take(view.Limit).Select(i => (byte)i).ToArray();
                return Answer(DuelKind.Lock) with { Indices = keep };
            case DuelKind.Chest:
                return Answer(DuelKind.Pick);
            case DuelKind.Reward:
                if (view.Visit == Visit.Merchant && Available(4)) return Answer(DuelKind.Claim, 4);
                if (view.Visit != Visit.Victory && Available(WillRun.Stop.Forge))
                {
                    int best = Enumerable.Range(0, view.Draw!.Length).Where(i => !view.Draw[i].Upgraded())
                        .OrderByDescending(i => Value(view.Draw[i])).FirstOrDefault(-1);
                    if (best >= 0) return Answer(DuelKind.Claim, WillRun.Stop.Forge, best);
                }
                if (view.Visit != Visit.Victory && Available(WillRun.Stop.Potion))
                    return Answer(DuelKind.Claim, WillRun.Stop.Potion);
                if (view.Visit == Visit.Rest && Available(2)) return Answer(DuelKind.Claim, 2);
                if (view.Visit == Visit.Merchant && Available(WillRun.Stop.Power))
                    return Answer(DuelKind.Claim, WillRun.Stop.Power);
                int choice = Enumerable.Range(0, view.Hand!.Length).Where(Available)
                    .OrderByDescending(i => Value(view.Hand[i])).FirstOrDefault(-1);
                return choice < 0 || (view.Draw!.Length > 16 && Value(view.Hand[choice]) < 6)
                    ? Answer(DuelKind.Pass) : Answer(DuelKind.Claim, choice);
            case DuelKind.Turn:
                break;
            default:
                return Answer(DuelKind.Pass);
        }

        var hand = view.Hand!;
        var enemies = view.Enemies!;
        var slots = Enumerable.Range(0, hand.Length);
        var targets = Enumerable.Range(0, enemies.Length);
        if (view.KeepOptions != 0)
        {
            int retain = slots.Where(i => (view.KeepOptions & (1 << i)) != 0)
                .OrderByDescending(i => Value(hand[i])).First();
            return Answer(DuelKind.Keep, retain);
        }
        foreach (int slot in slots.Where(Available).OrderByDescending(i => Value(hand[i])))
        {
            var card = hand[slot];
            var id = card.Base();
            int target = targets.Where(i => EnemyView.ValidSource(card, enemies, i))
                .OrderByDescending(i => id switch
                {
                    Sacrifice or Substitute => enemies[i].Primary ? enemies[i].Hp : 1000 + enemies[i].Hp,
                    Swap => enemies[i].Block,
                    _ when TurnDeck.IsAttack(card) => enemies[i].Hp - enemies[i].Weak + (enemies[i].Intent.Attacking ? 1000 : 0),
                    _ => -enemies[i].Hp - enemies[i].Block
                }).FirstOrDefault(-1);
            if (target < 0) continue;
            int extra = 0;
            if (TurnDeck.TwoTargets(card) && enemies.Length > 1)
                extra = targets.Where(i => i != target).OrderByDescending(i => enemies[i].Hp).First() + 1;
            int payment = 0;
            if (id is Dream or Shed or Errata or Hunger or Sink or Revert)
            {
                int cost = slots.Where(i => i != slot && TurnDeck.ValidPayment(card, hand[i], view.Form))
                    .OrderBy(i => Value(hand[i])).FirstOrDefault(-1);
                if (cost < 0 && id is Dream or Shed) continue;
                if (cost >= 0 && (id is Dream or Shed || Value(hand[cost]) <= 4)) payment = cost + 1;
            }
            return Answer(DuelKind.Play, slot, target, extra, payment);
        }
        if (view.Belt is { Length: > 0 })
            return Answer(DuelKind.Drink, target: targets.OrderByDescending(i => enemies[i].Hp).First());
        return Answer(DuelKind.Pass);
    }
}
