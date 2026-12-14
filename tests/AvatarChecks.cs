using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;
using static WillOfTheSpire.Rules.DrillCard;

internal static partial class Checks
{
    // Find a reproducible shuffle without relying on a specific SDK's Random sequence.
    private static TurnDeck Deal(Avatar form, params DrillCard[] wanted)
    {
        for (int seed = 0; seed < 1000; ++seed)
        {
            var deck = new TurnDeck(new Random(seed), form);
            deck.Begin();
            if (wanted.GroupBy(x => x).All(g => deck.Hand.Count(c => c == g.Key) >= g.Count()))
                return deck;
        }
        throw new InvalidOperationException("Impossible test hand.");
    }

    private static CardEffect Play(TurnDeck deck, DrillCard card)
    {
        int slot = deck.Hand.ToList().IndexOf(card);
        Assert(deck.TryResolve(slot, true, out var actual, out var effect) && actual == card, "play " + card);
        return effect;
    }

    private static void AvatarRules()
    {
        var beast = Deal(Avatar.CeremonialBeast, Stamp, Brake, Charge);
        Assert(Play(beast, Stamp) == new CardEffect(2, Vulnerable: 1), "first attack");
        Assert(Play(beast, Brake) == new CardEffect(Block: 7, Weak: 1), "skill between attacks");
        Assert(Play(beast, Charge) == new CardEffect(5, Vulnerable: 1, BreakGuard: true),
            "charge is the second attack");
        Assert(beast.Attacks == 2 && beast.ExhaustCount == 1 && !beast.HasPlay, "charge exhausted");
        beast.End();
        beast.Begin();
        Assert(beast.Attacks == 0 && beast.Skills == 0, "round counters reset");
        beast = Deal(Avatar.CeremonialBeast, Stamp, Stamp, Stamp);
        Play(beast, Stamp);
        Assert(Play(beast, Stamp) == new CardEffect(4, Vulnerable: 2), "second stamp");
        Assert(Play(beast, Stamp).TemporaryStrength == 2, "no third proc");

        var mother = Deal(Avatar.LagavulinMatriarch, Dream, Awaken);
        Play(mother, Dream);
        Assert(mother.Hand.Count == 3 && mother.ExhaustCount == 2 && mother.Energy == 3, "dream pays attack");
        mother.End();
        mother.End();
        mother.Begin();
        Assert(mother.Hand.Count == 8 && mother.Energy == 4, "dream stacks with sleep only once");
        mother.End();
        mother.Begin();
        Assert(mother.Hand.Count == 5 && mother.Energy == 3, "empty turn grants nothing");
        mother = Deal(Avatar.LagavulinMatriarch, Dream, Curl, Curl, Curl, Curl);
        Assert(!mother.TryPlay(mother.Hand.ToList().IndexOf(Dream),true,out _) &&
            mother.ExhaustCount == 0 && mother.Hand.Count == 5, "dream requires an attack");
        Assert(Play(mother, Curl) == new CardEffect(Block: 8, Weak: 1), "curl");
        mother.Tick(60);
        mother.Begin();
        Assert(mother.Hand.Count == 6 && mother.Energy == 4, "skills only at timeout");
        mother = Deal(Avatar.LagavulinMatriarch, Curl, Awaken);
        Play(mother, Curl);
        Assert(Play(mother, Awaken) == new CardEffect(3, Vulnerable: 1), "awaken");
        mother.End();
        mother.Begin();
        Assert(mother.Hand.Count == 5 && mother.Energy == 3, "attack cancels sleep");

        var giant = Deal(Avatar.WaterfallGiant, Seal, Seal, Seal, Vent);
        for (int i=0; i<3; ++i)
            Assert(Play(giant, Seal) == new CardEffect(Block:6, Weak:1), "seal");
        Assert(giant.Energy == 0 && giant.HasPlay && giant.Pressure == 3, "zero cost window");
        int vent = giant.Hand.ToList().IndexOf(Vent);
        Assert(!giant.TryPlay(vent,false,out _) && giant.Pressure == 3, "invalid vent keeps pressure");
        Assert(Play(giant, Vent).Block == 13 && giant.Pressure == 0 && !giant.HasPlay, "vent");
        giant = Deal(Avatar.WaterfallGiant, Seal, Seal);
        Play(giant, Seal);
        Play(giant, Seal);
        giant.End();
        giant.Begin();
        Assert(giant.Pressure == 2, "pressure crosses rounds");
        if (!giant.Hand.Contains(Surge)) { giant.End(); giant.Begin(); }
        Assert(Play(giant, Surge) == new CardEffect(3, Vulnerable:1) && giant.Pressure == 0, "surge");
        Assert(new TurnDeck(new Random(),Avatar.WaterfallGiant).Pressure == 0, "no carry between fights");
        Reject(() => new TurnDeck(new Random(),Avatar.Queen));
    }

    private static void Loopback()
    {
        var deck = Deal(Avatar.LagavulinMatriarch, Dream, Awaken);
        DuelMessage view = default;
        var loop = new LoopbackLink(0, frame => view = frame);
        EnemyView[] enemies = [new("目标甲", 40, 2, 1, 2, 0),new("B", 20, 6, 4, 0, 1)];
        loop.Exchange.Offer(deck,enemies);
        var slot = (byte)Array.IndexOf(view.Hand!, Dream);
        Assert(view.Form == Avatar.LagavulinMatriarch && (view.Playable & (1 << slot)) != 0, "usable dream");
        var action = new DuelMessage { Kind = DuelKind.Play, Slot = slot, Target = 1, Step = view.Step };
        loop.Submit(action);
        loop.Submit(action);
        var command = loop.Exchange.Take()!.Value;
        Assert(command.Target == 1 && command.Slot == slot && loop.Exchange.Take() is null, "deduped");
        Assert(deck.TryPlay(command.Slot, true, out var card) && card == Dream, "command reaches deck");
        Assert(view.Hand!.Length == 5 && deck.Hand.Count == 3 && !ReferenceEquals(view.Enemies, enemies),
            "wire state is detached");
        deck.End();
        deck.Begin();
        loop.Exchange.Offer(deck,enemies);
        Assert(view.Hand!.Length == 8 && view.Playable == 255 && view.Energy == 4, "eight-card hand transferred");
        loop.Submit(action);
        Assert(loop.Exchange.Take() is null, "stale action");
        loop.Submit(new() { Kind = DuelKind.Pass, Step = view.Step });
        Assert(loop.Exchange.Take() is {Kind:DuelKind.Pass}, "pass reaches simulation");

        deck = Deal(Avatar.WaterfallGiant, Seal, Seal, Seal, Vent);
        for (int i=0; i<3; ++i) Play(deck, Seal);
        loop.Exchange.Offer(deck,enemies);
        Assert(view.Pressure == 3 && view.Skills == 3 && view.Energy == 0, "public pressure");
        int index = Array.IndexOf(view.Hand!, Vent);
        Assert(view.Playable == (1 << index), "only free card playable");
        loop.Submit(new() {Kind=DuelKind.Play, Step=view.Step, Slot=(byte)(1-index), Target=0});
        Assert(loop.Exchange.Take() is null, "unplayable packet ignored");
        loop.Submit(new() {Kind=DuelKind.Play, Step=view.Step, Slot=(byte)index, Target=0});
        Assert(loop.Exchange.Take()?.Slot == index, "free card accepted");
        loop.Exchange.End();
        Assert(view.Kind == DuelKind.Waiting, "end closes loop");

        // Exercise many complete hands using only public frames to select a card.
        foreach (var form in new Avatar?[] { null, Avatar.CeremonialBeast, Avatar.LagavulinMatriarch, Avatar.WaterfallGiant })
        {
            var visited = new HashSet<DrillCard>();
            deck = new TurnDeck(new Random(404), form);
            for (int round = 1; round <= 30; round++)
            {
                deck.Begin();
                int actions = 0;
                while (deck.HasPlay)
                {
                    if (++actions > 10) throw new Exception("Non-terminating hand");
                    loop.Exchange.Offer(deck, enemies);
                    var playable = Enumerable.Range(0, view.Hand!.Length)
                        .Where(i => (view.Playable & (1 << i)) != 0)
                        .OrderBy(i => visited.Contains(view.Hand[i])).First();
                    loop.Submit(new() { Kind = DuelKind.Play, Step = view.Step,
                        Slot = (byte)playable, Target = (byte)(round % 2) });
                    var choice = loop.Exchange.Take() ?? throw new Exception("Dropped valid action");
                    if (!deck.TryPlay(choice.Slot, true, out var played) || played != view.Hand[playable] ||
                        deck.Energy != view.Energy - TurnDeck.Cost(played))
                        throw new Exception("Card or energy diverged");
                    visited.Add(played);
                }
                deck.End();
                loop.Exchange.End();
                if (deck.DrawCount + deck.DiscardCount + deck.ExhaustCount != 11)
                    throw new Exception("Pile count diverged");
            }
            Assert(visited.Count == 3, "all three cards exercised over 30 rounds");
        }
    }
}
