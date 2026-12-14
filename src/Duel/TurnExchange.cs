using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// The climber runs the only combat simulation, even when the Will is the Steam host.
// Every decision consumes its step before awaiting game commands.
internal sealed class TurnExchange(ulong will, Action<DuelMessage> send)
{
    private uint step;
    private DuelMessage? pending;
    private bool open;
    private byte targetCount;
    private byte handCount;
    private ushort playable;

    public void Offer(TurnDeck deck, EnemyView[] enemies)
    {
        if (!deck.Active || enemies.Length is < 1 or > 16 || deck.Hand.Count == 0)
            throw new InvalidOperationException("No playable turn.");
        pending = null;
        open = true;
        targetCount = (byte)enemies.Length;
        handCount = (byte)deck.Hand.Count;
        playable = 0;
        for (int i = 0; i < handCount; ++i)
            if (deck.CanPlay(i, true)) playable |= (ushort)(1 << i);
        send(new DuelMessage
        {
            Kind = DuelKind.Turn, Step = ++step, Hand = deck.Hand.ToArray(), Enemies = enemies,
            Form = deck.Form, Pressure = deck.Pressure, Playable = playable,
            Attacks = (byte)deck.Attacks, Skills = (byte)deck.Skills,
            Energy = (byte)deck.Energy, Round = deck.Round, Seconds = (byte)Math.Ceiling(deck.Remaining)
        });
    }

    public bool Receive(DuelMessage command, ulong sender)
    {
        if (sender != will || !open || command.Step != step ||
            command.Kind is not (DuelKind.Pass or DuelKind.Play)) return false;
        if (command.Kind == DuelKind.Play &&
            (command.Slot >= handCount || command.Target >= targetCount ||
             (playable & (1 << command.Slot)) == 0)) return false;
        open = false;
        pending = command;
        return true;
    }

    public DuelMessage? Take()
    {
        var result = pending;
        pending = null;
        return result;
    }

    public void End(bool finished = false)
    {
        pending = null;
        open = false;
        send(new DuelMessage { Kind = finished ? DuelKind.Finished : DuelKind.Waiting, Step = ++step });
    }
}
