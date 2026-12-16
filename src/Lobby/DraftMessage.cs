using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Lobby;

public enum PacketKind : byte { Query, Acknowledge, Reply, Snapshot, Consent, Checkpoint }

public struct DraftMessage : INetMessage
{
    // Keep the handshake layout stable and bump this tag with the manifest.
    public const uint Build = 0x000A00;
    public byte Consents;
    // The two low bits are approvals. The remaining bits bind them to one save policy.
    internal CheckpointMode Checkpoint
    {
        readonly get => (CheckpointMode)(Consents >> 2);
        set => Consents = (byte)((Consents & 3) | ((int)value << 2));
    }
    public uint Version;
    public PacketKind Kind;
    public uint Revision;
    public bool Volunteer;
    // Replies and snapshots never need both flags, so the handshake keeps its original size.
    public bool TrainingOnly;
    public DraftMode Mode;
    public Seat[]? Seats;
    public ulong? Winner;

    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => true;
    NetTransferMode INetMessage.Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;

    internal static DraftMessage Snapshot(Draft draft) => new()
    {
        Version = Build, Kind = PacketKind.Snapshot, Revision = draft.Revision,
        Mode = draft.Mode, Seats = draft.Seats.ToArray(), Winner = draft.Result?.Will
    };

    public void Serialize(PacketWriter writer)
    {
        writer.WriteUInt(Version);
        writer.WriteByte((byte)Kind);
        writer.WriteUInt(Revision);
        writer.WriteBool(Kind == PacketKind.Snapshot ? TrainingOnly : Volunteer);
        writer.WriteByte((byte)Mode);
        writer.WriteBool(Winner.HasValue);
        writer.WriteULong(Winner ?? 0);
        var seats = Seats ?? [];
        if (seats.Length > 4) throw new InvalidOperationException("Too many seats.");
        writer.WriteByte((byte)seats.Length);
        foreach (var s in seats)
        {
            writer.WriteULong(s.Id);
            writer.WriteBool(s.Compatible);
            writer.WriteBool(s.Volunteer);
        }
        if (Version >= 0x000300) writer.WriteByte(Consents);
    }

    public void Deserialize(PacketReader reader)
    {
        Version = reader.ReadUInt();
        Kind = (PacketKind)reader.ReadByte();
        Revision = reader.ReadUInt();
        bool flag = reader.ReadBool();
        Volunteer = Kind != PacketKind.Snapshot && flag;
        TrainingOnly = Kind == PacketKind.Snapshot && flag;
        Mode = (DraftMode)reader.ReadByte();
        bool winnerKnown = reader.ReadBool();
        ulong id = reader.ReadULong();
        Winner = winnerKnown ? id : null;
        int count = reader.ReadByte();
        if (count > 4) throw new InvalidDataException("Invalid seat count.");
        Seats = new Seat[count];
        for (int i = 0; i < count; ++i)
            Seats[i] = new Seat(reader.ReadULong(), reader.ReadBool(), reader.ReadBool());
        Consents = Version >= 0x000300 ? reader.ReadByte() : (byte)0;
    }
}
