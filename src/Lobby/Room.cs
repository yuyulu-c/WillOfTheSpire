using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Lobby;

// Identical controller for a real game lobby and offline seat simulation.
internal sealed class Room(ulong local, ulong host, Action<DraftMessage> send)
{
    private readonly Draft draft = new(host);
    private DraftMessage state;
    public bool IsHost => local == host;
    public bool IsCompatible => state.Version is 0 or DraftMessage.Build;
    public bool CanDraw => IsHost && draft.CanDraw;
    public DraftMode Mode => state.Mode;
    public uint Revision => state.Revision;
    public IReadOnlyList<Seat> Seats => state.Seats ?? [];
    public ulong? Winner => state.Winner;
    public ulong Local => local;
    private byte approvals;
    private int Bit(ulong id) => Seats.Count == 2 && Seats[0].Id == id ? 1 :
        Seats.Count == 2 && Seats[1].Id == id ? 2 : 0;
    public bool Approved => (state.Consents & Bit(local)) != 0;
    public bool DuelReady => state.Consents == 3 && Winner.HasValue && IsCompatible &&
        Seats.Count == 2 && Seats.All(s => s.Compatible);
    public event Action? Changed;

    // No selection means a normal run. Direct is a real drill, not the default.
    public DrillMode? Practice { get; private set; }

    public void SelectPractice(DrillMode? mode)
    {
        Practice = IsCompatible && Winner.HasValue && Seats.Count == 2 &&
            mode is DrillMode choice && Enum.IsDefined(choice) ? choice : null;
        Changed?.Invoke();
    }

    public RunSeats? BindPractice(IEnumerable<ulong> players, ulong localId)
    {
        if (Practice is not DrillMode choice || !IsCompatible) return null;
        var seats = RunSeats.Bind(Winner, Seats, players, localId, true);
        return seats is null ? null : seats with { Practice = choice };
    }

    public void Consent()
    {
        if (Approved || !IsCompatible || Seats.Count != 2 || !Winner.HasValue) return;
        var request = new DraftMessage
        {
            Kind = PacketKind.Consent, Version = DraftMessage.Build, Revision = Revision
        };
        if (IsHost) Handle(request, local);
        else send(request);
    }

    public void Start(DraftMode mode, IEnumerable<ulong> members)
    {
        if (!IsHost) return;
        draft.Reset(mode, members);
        Practice = null;
        approvals = 0;
        Publish();
    }

    public void Refresh()
    {
        if (!IsHost) send(new() { Version = DraftMessage.Build, Kind = PacketKind.Query });
    }

    public void Volunteer(bool value)
    {
        if (Mode != DraftMode.Volunteer || Winner.HasValue || !IsCompatible) return;
        var message = new DraftMessage
        {
            Version = DraftMessage.Build, Kind = PacketKind.Reply,
            Revision = state.Revision, Volunteer = value
        };
        if (IsHost) Handle(message, local);
        else send(message);
    }

    public void Draw()
    {
        if (!CanDraw) return;
        draft.Draw(Random.Shared);
        Publish();
    }

    public void Handle(DraftMessage message, ulong sender)
    {
        if (IsHost)
        {
            if (message.Kind == PacketKind.Consent && message.Version == DraftMessage.Build &&
                message.Revision == Revision && Winner.HasValue && Bit(sender) != 0 &&
                (approvals & Bit(sender)) == 0)
            {
                approvals |= (byte)Bit(sender);
                Publish();
            }
            else if (message.Kind == PacketKind.Query && Mode != DraftMode.Off &&
                Seats.Any(s => s.Id == sender))
                Publish();
            else if (message.Kind == PacketKind.Acknowledge &&
                Seats.Any(s => s.Id == sender && !s.Compatible) &&
                draft.Receive(sender, message.Revision, message.Version == DraftMessage.Build, false))
                Publish();
            else if (message.Kind == PacketKind.Reply &&
                draft.Receive(sender, message.Revision, message.Version == DraftMessage.Build, message.Volunteer))
                Publish();
            return;
        }

        if (sender != host || message.Kind != PacketKind.Snapshot || message.Revision < state.Revision ||
            message.Seats is not { Length: >= 1 and <= 4 } seats ||
            !Enum.IsDefined(message.Mode) || !seats.Any(s => s.Id == local) ||
            !seats.Any(s => s.Id == host) || seats.DistinctBy(s => s.Id).Count() != seats.Length ||
            (message.Winner is ulong id && !seats.Any(s => s.Id == id))) return;

        state = message;
        Changed?.Invoke();
        if (IsCompatible && Mode != DraftMode.Off && !seats.Single(s => s.Id == local).Compatible)
            send(new() { Kind = PacketKind.Acknowledge, Revision = state.Revision, Version = DraftMessage.Build });
    }

    private void Publish()
    {
        state = DraftMessage.Snapshot(draft);
        state.Consents = approvals;
        Changed?.Invoke();
        send(state);
    }
}

internal sealed class LobbyLink : IDisposable
{
    private readonly StartRunLobby lobby;
    private readonly INetGameService net;
    public Room Room { get; }

    public LobbyLink(StartRunLobby lobby)
    {
        this.lobby = lobby;
        net = lobby.NetService;
        ulong host = net.Type == NetGameType.Host ? net.NetId :
            ((INetClientGameService)net).NetClient?.HostNetId
            ?? throw new InvalidOperationException("No active host.");
        Room = new Room(net.NetId, host, message => net.SendMessage(message));
        net.RegisterMessageHandler<DraftMessage>(Room.Handle);
        lobby.PlayerConnected += MembersChanged;
        lobby.PlayerDisconnected += MembersChanged;
    }

    public ulong[] Members() => lobby.Players.OrderBy(p => p.slotId).Select(p => p.id).ToArray();

    private void MembersChanged(MegaCrit.Sts2.Core.Entities.Multiplayer.StartRunLobbyPlayer player)
    {
        if (Room.IsHost && Room.Mode != DraftMode.Off)
        {
            var members = Members();
            if (members.Length is >= 1 and <= 4 && members.Contains(Room.Local))
                Room.Start(Room.Mode, members);
        }
    }

    public void Dispose()
    {
        lobby.PlayerConnected -= MembersChanged;
        lobby.PlayerDisconnected -= MembersChanged;
        net.UnregisterMessageHandler<DraftMessage>(Room.Handle);
    }
}
