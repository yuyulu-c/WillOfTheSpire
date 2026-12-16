using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

internal sealed class DuelSession : IDisposable
{
    private readonly INetGameService net;
    private readonly ulong remote;
    private readonly DuelPulse pulse;
    public bool Suspended => pulse.Phase == LinkPhase.Waiting;
    private bool closed;
    private long nextRefresh;
    private MegaCrit.Sts2.Core.Map.ActMap? lastMap;
    private MegaCrit.Sts2.Core.Map.MapCoord? lastCoord;
    private uint mapRevision;
    public bool Disposed { get; private set; }
    public bool Connected => !closed && net.IsConnected;
    public bool Expedition { get; }
    public RunSeats Seats { get; }
    public StartRunLobby Lobby { get; }
    public TurnExchange? Exchange { get; }
    public WillConsole? Console { get; }
    public RunState? Run { get; set; }
    public MegaCrit.Sts2.Core.Entities.Players.Player? SelectedClimber { get; set; }

    public DuelSession(NCharacterSelectScreen screen, StartRunLobby lobby, RunSeats seats)
    {
        Seats = seats;
        Expedition = seats.Practice == DrillMode.Expedition;
        Lobby = lobby;
        net = lobby.NetService;
        remote = seats.IsWill ? seats.Roster.Climbers.Single() : seats.Roster.Will;
        pulse = new DuelPulse(remote, seats.IsWill ? 0 : (ulong)Random.Shared.NextInt64(1, long.MaxValue));
        if (seats.IsWill)
            Console = new WillConsole(screen, Send, remote: true);
        else
            Exchange = new TurnExchange(remote, Send);
        net.RegisterMessageHandler<DuelMessage>(Receive);
        net.Disconnected += Disconnected;
        if (net is INetHostGameService host) host.ClientDisconnected += ClientLeft;
        Log.Info($"[WillOfTheSpire] Duel: {(seats.IsWill ? "Will" : "Climber")} / {net.Type}");
    }

    private void Send(DuelMessage message)
    {
        if (!Connected) return;
        if (pulse.Phase != LinkPhase.Live && message.Kind is not (DuelKind.Pulse or DuelKind.Finished)) return;
        message.Session = pulse.Session;
        try
        {
            // A chapter draft, shop or hand must never be broadcast to other peers.
            if (net is INetHostGameService) net.SendMessage(message, remote);
            else net.SendMessage(message);
        }
        catch (Exception ex)
        {
            Log.Warn("[WillOfTheSpire] Duel send interrupted: " + ex.Message);
            if (!net.IsConnected) LostLink();
        }
    }

    private void Receive(DuelMessage message, ulong sender)
    {
        if (closed || remote != sender) return;
        if (message.Kind == DuelKind.Pulse)
        {
            if (pulse.Reply(message, sender) is { } reply) Send(reply);
            return;
        }
        if (message.Kind == DuelKind.Echo)
        {
            if (pulse.Recover(message, sender, Environment.TickCount64))
            {
                lastMap = null;
                Exchange!.RestoreControl();
            }
            return;
        }
        if (!pulse.Accepts(message, sender)) return;
        if (Exchange is not null)
        {
            if (message.Kind == DuelKind.Refresh)
            {
                if (Environment.TickCount64 < nextRefresh) return;
                nextRefresh = Environment.TickCount64 + 750;
            }
            Exchange.Receive(message, sender);
        }
        else if (message.Kind == DuelKind.Route) Console?.SetRoute(message);
        else if (message.Kind == DuelKind.Clock) Console?.Synchronize(message);
        else if (message.Selecting || message.Kind is DuelKind.ChestResult or DuelKind.Reveal or DuelKind.Turn or DuelKind.Waiting or DuelKind.Finished
            or DuelKind.Resolved or DuelKind.PotionUsed or DuelKind.Reward or DuelKind.Receipt or DuelKind.Library)
            Console?.Update(message);
    }

    private void ClientLeft(ulong player, NetErrorInfo info)
    {
        if (player == remote) Disconnected(info);
    }

    private void Disconnected(NetErrorInfo info) => LostLink();

    private void LostLink()
    {
        if (closed) return;
        closed = true;
        pulse.Close();
        if (Exchange is not null)
        {
            Exchange.TakeOver();
            Log.Info("[WillOfTheSpire] Will disconnected; switching to automatic decisions.");
        }
        else
        {
            Console?.LostClimber();
            Log.Info("[WillOfTheSpire] Climber connection lost. No victory awarded.");
        }
    }

    public void Pump()
    {
        if (Connected && pulse.Tick(Environment.TickCount64) is { } ping) Send(ping);
        if (Connected) net.Update();
        if (!Connected) LostLink();
        else if (pulse.Phase == LinkPhase.Delegated) Exchange?.TakeOver();
        else if (Suspended) return;
        else if (Run is { Map: { } map } run &&
            (!ReferenceEquals(map, lastMap) || !Nullable.Equals(run.CurrentMapCoord, lastCoord)))
        {
            // Travel can overlap a decision. Map revisions never consume a command step.
            lastMap = map;
            lastCoord = run.CurrentMapCoord;
            try
            {
                Send(new() { Kind = DuelKind.Route, Step = ++mapRevision, Route = RouteView.Capture(run) });
            }
            catch (Exception error)
            {
                Log.Warn("[WillOfTheSpire] Route update skipped: " + error.Message);
            }
        }
    }

    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        if (Connected) Exchange?.End(true);
        closed = true;
        pulse.Close();
        net.UnregisterMessageHandler<DuelMessage>(Receive);
        net.Disconnected -= Disconnected;
        if (net is INetHostGameService host) host.ClientDisconnected -= ClientLeft;
        Console?.Close();
        if (Exchange is not null && net.IsConnected) net.Disconnect(NetError.Quit);
    }
}
