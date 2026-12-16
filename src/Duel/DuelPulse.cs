namespace WillOfTheSpire.Duel;

internal enum LinkPhase { Waiting, Live, Delegated, Closed }

// A session has exactly one authority and one Will. Only a recent round trip
// on this transport can reopen input. A disconnected transport stays retired.
internal sealed class DuelPulse(ulong remote, ulong session)
{
    private readonly bool authority = session != 0;
    private uint sent, received;
    private long? lastAnswer;
    private long lastRequest, previousRequest;
    public ulong Session { get; private set; } = session;
    public LinkPhase Phase { get; private set; } = LinkPhase.Waiting;

    public DuelMessage? Tick(long now)
    {
        if (!authority || Phase == LinkPhase.Closed) return null;
        lastAnswer ??= now;
        long silence = now - lastAnswer.Value;
        if (silence >= 20_000) Phase = LinkPhase.Delegated;
        else if (silence >= 6_000) Phase = LinkPhase.Waiting;
        if (sent > 0 && now - lastRequest < 2_000) return null;
        previousRequest = lastRequest;
        lastRequest = now;
        return new() { Kind = DuelKind.Pulse, Step = ++sent, Session = Session };
    }

    public DuelMessage? Reply(DuelMessage pulse, ulong sender)
    {
        if (authority || Phase == LinkPhase.Closed || sender != remote || pulse.Kind != DuelKind.Pulse ||
            pulse.Step <= received || pulse.Session == 0 || (Session != 0 && pulse.Session != Session)) return null;
        received = pulse.Step;
        Session = pulse.Session;
        Phase = LinkPhase.Live;
        return pulse with { Kind = DuelKind.Echo };
    }

    // True only on the edge, never on each healthy heartbeat.
    public bool Recover(DuelMessage echo, ulong sender, long now)
    {
        var requestedAt = echo.Step == sent ? lastRequest : previousRequest;
        if (!authority || Phase == LinkPhase.Closed || sender != remote || echo.Kind != DuelKind.Echo ||
            echo.Session != Session || echo.Step <= received || echo.Step > sent || sent - echo.Step > 1 ||
            now < requestedAt || now - requestedAt > 4_000) return false;
        received = echo.Step;
        lastAnswer = now;
        bool restored = Phase != LinkPhase.Live;
        Phase = LinkPhase.Live;
        return restored;
    }

    public bool Accepts(DuelMessage frame, ulong sender) => Phase == LinkPhase.Live &&
        sender == remote && frame.Session == Session && frame.Kind is not (DuelKind.Pulse or DuelKind.Echo);

    public void Close() => Phase = LinkPhase.Closed;
}
