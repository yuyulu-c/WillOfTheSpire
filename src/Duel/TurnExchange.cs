using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// The climber runs the only combat simulation, even when the Will is the Steam host.
// Every decision consumes its step before awaiting game commands.
internal sealed class TurnExchange(ulong will, Action<DuelMessage> send)
{
    private uint step;
    private DuelMessage? pending;
    private bool open;
    private DuelMessage offer;
    private bool paused;
    private bool clockSent, refreshOnResume;
    public bool Automatic { get; private set; }
    public bool HasAccepted => pending is not null;

    // A command already accepted keeps priority across a controller change.
    public void TakeOver() => Automatic = true;
    private DuelMessage? library;

    internal void RestoreControl()
    {
        Automatic = false;
        if (open)
        {
            if (offer.Seconds > 0) Reissue();
            return;
        }
        // Never consume a step between taking an action and its receipt.
        if (HasAccepted || offer.Kind != DuelKind.Waiting) return;
        send(new() { Kind = DuelKind.Waiting, Step = ++step });
        if (library is { } book) send(book with { Step = ++step });
    }
    private bool reward;
    public event Action<DuelMessage>? Observed;
    private void Publish(DuelMessage frame)
    {
        if (open)
        {
            offer = frame;
            paused = clockSent = refreshOnResume = false;
        }
        send(frame);
        // Never project the Will's private decisions, shop or inventory onto the climber HUD.
        if (frame.Public) Observed?.Invoke(frame with { Deck = null });
    }
    private EnemyView[] field = [];
    private byte targetCount;
    private byte handCount;
    private ushort playable, keepOptions;
    private Avatar? form;
    private DrillCard[] hand = [];
    private int potionCount;
    private DrillCard[] upgradePool = [];

    private DuelMessage choice;
    private byte[]? marked;
    public int[] Kept => (marked ?? []).Select(i => (int)i).ToArray();

    public void Choose(DuelMessage frame)
    {
        if (!frame.Selecting) throw new ArgumentException("Not a private selection.");
        pending = null;
        marked = null;
        open = true;
        frame.Step = ++step;
        frame.Seconds = frame.Kind == DuelKind.Chest ? (byte)30 : (byte)60;
        choice = frame;
        Publish(frame);
    }

    private bool Select(DuelMessage command)
    {
        if (command.Kind == DuelKind.Pass) return Accept(command);
        if (choice.Kind == DuelKind.Carry)
        {
            if (command.Kind is not (DuelKind.Mark or DuelKind.Lock) ||
                command.Indices is not { } indices || indices.Length > choice.Limit ||
                indices.Distinct().Count() != indices.Length || indices.Any(i => i >= choice.Draw!.Length))
                return false;
            marked = indices.Order().ToArray();
            return command.Kind == DuelKind.Mark || Accept(command);
        }
        int count = choice.Kind == DuelKind.Chest ? 1 : choice.Options!.Length;
        return command.Kind == DuelKind.Pick && command.Slot < count && Accept(command);
    }

    public void Reveal(Avatar avatar) => Publish(new() { Kind = DuelKind.Reveal, Step = ++step, Form = avatar });
    public void ChestResult(int gain) => Publish(new() { Kind = DuelKind.ChestResult, Step = ++step, Gain = gain });

    public void Sync(WillRun run)
    {
        library = DuelMessage.Book(run);
        Publish(library.Value with { Step = ++step });
    }

    public void Offer(TurnDeck deck, EnemyView[] enemies, WillRun? run = null, ClimberView climber = default)
    {
        if (!deck.Active || enemies.Length is < 1 or > 16 || (deck.Hand.Count == 0 && run is not { Potions.Count: > 0 }))
            throw new InvalidOperationException("No playable turn.");
        pending = null;
        choice = default;
        open = true;
        reward = false;
        potionCount = run?.Potions.Count ?? 0;
        form = deck.Form;
        keepOptions = deck.KeepOptions;
        field = enemies.ToArray();
        deck.RefreshTargets(field.Select(e => (e.Hp, e.Primary, e.Protected)));
        targetCount = (byte)enemies.Length;
        handCount = (byte)deck.Hand.Count;
        hand = deck.Hand.ToArray();
        playable = 0;
        for (int i = 0; i < handCount; ++i)
        {
            if (deck.CanPlay(i, true)) playable |= (ushort)(1 << i);
        }
        Publish(new DuelMessage
        {
            Kind = DuelKind.Turn, Step = ++step, Climber = climber, Hand = deck.Hand.ToArray(), Enemies = enemies,
            Deck = run?.Deck.ToArray(),
            Draw = deck.DrawView(), Discard = deck.DiscardView(), Exhaust = deck.ExhaustView(),
            KeepOptions = keepOptions, Retained = deck.Retained,
            Discount = deck.Discount, Shuffled = deck.Shuffled, Legacies = (byte)deck.ActiveLegacies,
            Belt = run?.Potions.ToArray(), Gold = run?.Gold ?? 0,
            Form = deck.Form, Pressure = deck.Pressure, Playable = playable,
            Attacks = (byte)deck.Attacks, Skills = (byte)deck.Skills,
            Energy = (byte)deck.Energy, Round = deck.Round, Seconds = (byte)Math.Ceiling(deck.Remaining)
        });
    }

    public void Resolved(DuelMessage play) => Publish(new()
    {
        Kind = DuelKind.Resolved, Step = ++step, Slot = play.Slot, Target = play.Target, Payment = play.Payment, Extra = play.Extra
    });

    public void PotionUsed(DuelMessage command)
    {
        if (open || HasAccepted || offer.Kind != DuelKind.Turn || command.Kind != DuelKind.Drink ||
            command.Step != step || command.Step != offer.Step || command.Slot >= potionCount ||
            command.Target >= targetCount) return;
        Publish(new()
        {
            Kind = DuelKind.PotionUsed, Step = ++step, Slot = command.Slot, Target = command.Target
        });
    }

    // Private acknowledgement only after the inventory actually changed.
    public void Receipt(DuelMessage claim, WillRun run)
    {
        if (open || pending is not null || offer.Kind != DuelKind.Reward || claim.Kind != DuelKind.Claim ||
            claim.Step != step || claim.Step != offer.Step) return;
        Publish(new()
        {
            Kind = DuelKind.Receipt, Step = ++step, Slot = claim.Slot, Target = claim.Target,
            Bottle = claim.Slot == WillRun.Stop.Potion ? run.Potions.Last() : null
        });
    }

    public void OfferReward(WillRun run, Spoils offer, Avatar? form)
    {
        pending = null;
        choice = default;
        open = reward = true;
        playable = 7;
        Publish(new()
        {
            Kind = DuelKind.Reward, Step = ++step, Hand = offer.Choices.ToArray(),
            Draw = run.Deck.ToArray(), Belt = run.Potions.ToArray(), Gold = run.Gold, Gain = offer.Gold,
            Seconds = 30, Form = form, Relic = offer.Relic, Playable = playable
        });
    }

    public void OfferStop(WillRun run, WillRun.Stop visit, Avatar? form, int seconds)
    {
        pending = null;
        choice = default;
        open = reward = true;
        playable = visit.Available;
        upgradePool = run.Deck.ToArray();
        Publish(new()
        {
            Kind = DuelKind.Reward, Step = ++step, Hand = visit.Choices.ToArray(),
            Draw = upgradePool.ToArray(), Gold = run.Gold, Visit = visit.Kind,
            Bottle = visit.Bottle, Belt = run.Potions.ToArray(),
            Seconds = (byte)seconds, Form = form, Relic = visit.Stock, Playable = playable, Sold = visit.Sold
        });
    }

    // Clock packets do not consume a decision step or reset targeting on the client.
    public void Clock(int seconds, bool frozen, bool transmit = true)
    {
        if (!open) return;
        byte remaining = (byte)Math.Clamp(seconds, 0, offer.Seconds);
        if (clockSent && remaining == offer.Seconds && frozen == paused) return;
        offer.Seconds = remaining;
        paused = frozen;
        if (!paused && refreshOnResume && remaining > 0)
        {
            Reissue(transmit);
            return;
        }
        clockSent = true;
        if (transmit && !Automatic) send(new() { Kind = DuelKind.Clock, Step = step, Seconds = remaining, Paused = frozen });
    }

    public bool Receive(DuelMessage command, ulong sender)
    {
        if (Automatic || sender != will) return false;
        if (!open || command.Step != step || pending is not null || (clockSent && offer.Seconds == 0)) return false;
        if (command.Kind != DuelKind.Refresh)
        {
            // A click may already be in flight when a global pause begins. Don't
            // commit it, and restore the client's controls on the next resume.
            if (!paused) return Validate(command);
            refreshOnResume = true;
            return false;
        }
        Reissue();
        return true;
    }

    private void Reissue(bool transmit = true)
    {
        refreshOnResume = false;
        // Recover the current private view, not an earlier state of the simulation.
        // Retire the old command token without re-rolling rewards or restarting time.
        offer.Step = ++step;
        if (offer.Kind == DuelKind.Carry) offer.Indices = marked?.ToArray();
        if (offer.Kind == DuelKind.Turn) offer.Shuffled = false;
        send(offer);
        clockSent = false;
        Clock(offer.Seconds, paused, transmit);
    }

    private bool Validate(DuelMessage command)
    {
        if (!open || command.Step != step) return false;
        if (choice.Selecting) return Select(command);
        if (!reward && keepOptions != 0 && command.Kind != DuelKind.Pass)
        {
            if (command.Kind != DuelKind.Keep || (command.Slot != byte.MaxValue &&
                (command.Slot >= handCount || (keepOptions & (1 << command.Slot)) == 0))) return false;
            return Accept(command);
        }
        if (command.Kind == DuelKind.Claim)
        {
            if (!reward || command.Slot > WillRun.Stop.Power || (playable & (1 << command.Slot)) == 0)
                return false;
            if (command.Slot == WillRun.Stop.Forge &&
                (command.Target >= upgradePool.Length || upgradePool[command.Target].Upgraded()))
                return false;
        }
        else if (command.Kind == DuelKind.Drink)
        {
            if (reward || command.Slot >= potionCount || command.Target >= targetCount) return false;
        }
        else if (command.Kind == DuelKind.Play)
        {
            if (reward || command.Slot >= handCount || command.Target >= targetCount ||
                (playable & (1 << command.Slot)) == 0) return false;
            var id = hand[command.Slot];
            if (!EnemyView.ValidSource(id, field, command.Target)) return false;
            if (TurnDeck.TwoTargets(id))
                return command.Payment == 0 && (targetCount == 1 ? command.Extra == 0 :
                    command.Extra > 0 && command.Extra <= targetCount && command.Extra != command.Target + 1)
                    && Accept(command);
            if (id.Base() == DrillCard.Shed && command.Payment == 0) return false;
            if (command.Payment > 0 && (command.Payment > handCount || command.Payment == command.Slot + 1 ||
                !TurnDeck.ValidPayment(id, hand[command.Payment - 1], form))) return false;
            if (command.Extra > 0 && (id.Base() != DrillCard.Sink || command.Payment == 0 ||
                command.Extra > handCount || command.Extra == command.Payment || command.Extra == command.Slot + 1))
                return false;
        }
        else if (command.Kind != DuelKind.Pass) return false;
        return Accept(command);
    }

    private bool Accept(DuelMessage command)
    {
        open = false;
        pending = command;
        return true;
    }

    public DuelMessage? Take()
    {
        if (Automatic && open && !paused && (!clockSent || offer.Seconds > 0) && !Validate(WillPilot.Decide(offer, marked)))
            Validate(new() { Kind = DuelKind.Pass, Step = step });
        var result = pending;
        pending = null;
        return result;
    }

    public void End(bool finished = false)
    {
        pending = null;
        choice = default;
        open = false;
        offer = default;
        Publish(new DuelMessage { Kind = finished ? DuelKind.Finished : DuelKind.Waiting, Step = ++step });
    }
}
