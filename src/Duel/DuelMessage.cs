using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

public enum DuelKind : byte { Waiting, Turn, Play, Pass, Finished }
public readonly record struct EnemyView(string Name, int Hp, int Block, int Strength, int Weak, int Vulnerable);

// Only visible enemy state and the Will's own hand cross the link.
public struct DuelMessage : INetMessage
{
    public DuelKind Kind;
    public uint Step;
    public byte Slot;
    public byte Target;
    public int Round;
    public byte Energy;
    public byte Seconds;
    internal Avatar? Form;
    public int Pressure;
    public byte Attacks;
    public byte Skills;
    public ushort Playable;
    internal DrillCard[]? Hand;
    public EnemyView[]? Enemies;
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteByte((byte)Kind);
        writer.WriteUInt(Step);
        if (Kind == DuelKind.Play)
        {
            writer.WriteByte(Slot);
            writer.WriteByte(Target);
        }
        if (Kind != DuelKind.Turn) return;
        if (Hand is not { Length: >= 1 and <= 10 } || Enemies is not { Length: >= 1 and <= 16 })
            throw new InvalidDataException("Invalid drill frame.");
        writer.WriteInt(Round);
        writer.WriteByte(Energy);
        writer.WriteByte(Seconds);
        writer.WriteByte(Form is Avatar form ? (byte)form : byte.MaxValue);
        writer.WriteInt(Pressure);
        writer.WriteByte(Attacks);
        writer.WriteByte(Skills);
        writer.WriteUShort(Playable);
        writer.WriteByte((byte)Hand.Length);
        foreach (var card in Hand) writer.WriteByte((byte)card);
        writer.WriteByte((byte)Enemies.Length);
        foreach (var e in Enemies)
        {
            writer.WriteString(e.Name);
            writer.WriteInt(e.Hp);
            writer.WriteInt(e.Block);
            writer.WriteInt(e.Strength);
            writer.WriteInt(e.Weak);
            writer.WriteInt(e.Vulnerable);
        }
    }

    public void Deserialize(PacketReader reader)
    {
        this = default;
        Kind = (DuelKind)reader.ReadByte();
        Step = reader.ReadUInt();
        if (Kind == DuelKind.Play)
        {
            Slot = reader.ReadByte();
            Target = reader.ReadByte();
        }
        if (Kind != DuelKind.Turn) return;
        Round = reader.ReadInt();
        Energy = reader.ReadByte();
        Seconds = reader.ReadByte();
        byte form = reader.ReadByte();
        if (form != byte.MaxValue)
        {
            if (!Enum.IsDefined((Avatar)form)) throw new InvalidDataException("Unknown avatar.");
            Form = (Avatar)form;
        }
        Pressure = reader.ReadInt();
        Attacks = reader.ReadByte();
        Skills = reader.ReadByte();
        Playable = reader.ReadUShort();
        var count = reader.ReadByte();
        if (count is < 1 or > 10) throw new InvalidDataException("Invalid drill hand.");
        Hand = new DrillCard[count];
        for (int i = 0; i < count; ++i)
        {
            Hand[i] = (DrillCard)reader.ReadByte();
            if (!Enum.IsDefined(Hand[i])) throw new InvalidDataException("Unexpected card.");
        }
        count = reader.ReadByte();
        if (count is < 1 or > 16) throw new InvalidDataException("Invalid target count.");
        Enemies = new EnemyView[count];
        for (int i = 0; i < count; ++i)
            Enemies[i] = new(reader.ReadString(), reader.ReadInt(), reader.ReadInt(),
                reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
    }
}
