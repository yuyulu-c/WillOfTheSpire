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
    private bool closed;
    public bool Connected => !closed && net.IsConnected;
    public StartRunLobby Lobby { get; }
    public TurnExchange? Exchange { get; }
    public WillConsole? Console { get; }
    public RunState? Run { get; set; }
    public MegaCrit.Sts2.Core.Entities.Players.Player? SelectedClimber { get; set; }

    public DuelSession(NCharacterSelectScreen screen, StartRunLobby lobby, RunSeats seats)
    {
        Lobby = lobby;
        net = lobby.NetService;
        remote = seats.IsWill ? seats.Roster.Climbers.Single() : seats.Roster.Will;
        if (seats.IsWill)
            Console = new WillConsole(screen, Send);
        else
            Exchange = new TurnExchange(remote, Send);
        net.RegisterMessageHandler<DuelMessage>(Receive);
        net.Disconnected += Disconnected;
        if (net is INetHostGameService host) host.ClientDisconnected += ClientLeft;
        Log.Info($"[WillOfTheSpire] Duel: {(seats.IsWill ? "Will" : "Climber")} / {net.Type}");
    }

    private void Send(DuelMessage message)
    {
        if (Connected) net.SendMessage(message);
    }

    private void Receive(DuelMessage message, ulong sender)
    {
        if (closed || remote != sender) return;
        if (Exchange is not null)
            Exchange.Receive(message, sender);
        else if (message.Kind is DuelKind.Turn or DuelKind.Waiting or DuelKind.Finished)
            Console?.Update(message);
    }

    private void ClientLeft(ulong player, NetErrorInfo info)
    {
        if (player == remote) Disconnected(info);
    }

    private void Disconnected(NetErrorInfo info)
    {
        if (closed) return;
        closed = true;
        Console?.Update(new() { Kind = DuelKind.Finished, Step = uint.MaxValue });
        Log.Info("[WillOfTheSpire] Peer left; pending Will turns will be skipped.");
    }

    public void Pump()
    {
        if (Connected) net.Update();
    }

    public void Dispose()
    {
        if (Connected) Exchange?.End(true);
        closed = true;
        net.UnregisterMessageHandler<DuelMessage>(Receive);
        net.Disconnected -= Disconnected;
        if (net is INetHostGameService host) host.ClientDisconnected -= ClientLeft;
        Console?.Close();
        if (Exchange is not null && net.IsConnected) net.Disconnect(NetError.Quit);
    }
}
