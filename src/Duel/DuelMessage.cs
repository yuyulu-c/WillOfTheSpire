using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

public enum DuelKind : byte { Waiting, Turn, Play, Pass, Finished, Resolved, Reward, Claim, Drink, Library, Keep,
    Avatars, Carry, Pick, Mark, Lock, Chest, ChestResult, Reveal, Clock, Refresh, Receipt, Route, PotionUsed,
    Pulse, Echo }
public readonly record struct EnemyView(string Name, int Hp, int Block, int Strength, int Weak, int Vulnerable,
    bool Primary = true, bool Protected = false)
{
    internal IntentView Intent { get; init; }

    internal static bool ValidSource(DrillCard card, EnemyView[] field, int index)
    {
        if ((uint)index >= field.Length) return false;
        var target = field[index];
        return card.Base() switch
        {
            DrillCard.Defiance => !target.Protected,
            DrillCard.Sacrifice => field.Length > 1 && (target.Hp > TurnDeck.BloodPrice(card) ||
                field.Where((_, i) => i != index).Any(e => e.Primary)),
            _ => true
        };
    }
}

// Only visible enemy state and the Will's own cards cross the link.
public struct DuelMessage : INetMessage
{
    public DuelKind Kind;
    public uint Step;
    internal ulong Session;
    internal RouteView? Route;
    internal Avatar[]? Options;
    internal byte[]? Indices;
    internal byte Limit;
    internal string? Treasure;
    internal bool Public => Kind is DuelKind.Turn or DuelKind.Resolved or DuelKind.PotionUsed or DuelKind.Reveal or DuelKind.Waiting or DuelKind.Finished;
    internal bool Selecting => Kind is DuelKind.Avatars or DuelKind.Carry or DuelKind.Chest;
    public byte Slot;
    public byte Target;
    // Zero selects the first valid payment. Otherwise this is a one-based hand slot.
    public byte Payment;
    // One-based secondary creature or second exhaust slot, according to card type.
    public byte Extra;
    internal bool Discount;
    internal ushort KeepOptions, Retained;
    public int Round;
    public byte Energy;
    public byte Seconds;
    internal bool Paused;
    internal Avatar? Form;
    public int Pressure;
    public byte Attacks;
    public byte Skills;
    public ushort Playable;
    internal DrillCard[]? Hand;
    internal DrillCard[]? Draw, Discard, Exhaust, Deck;
    internal bool Shuffled;
    internal int Gold, Gain;
    internal WillRelic? Relic;
    internal Visit Visit;
    internal byte Sold;
    internal byte Legacies;
    internal Brew[]? Belt;
    internal Brew? Bottle;
    internal WillRelic[]? Relics;

    internal static DuelMessage Book(WillRun run) => new()
    {
        Kind = DuelKind.Library, Form = run.Form, Gold = run.Gold, Draw = run.Deck.ToArray(),
        Belt = run.Potions.ToArray(), Relics = run.Relics.ToArray()
    };
    internal ClimberView Climber;
    public EnemyView[]? Enemies;
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;

    private static void WriteCards(PacketWriter writer, DrillCard[]? cards, int min, int max)
    {
        if (cards is null || cards.Length < min || cards.Length > max)
            throw new InvalidDataException("Invalid card count.");
        writer.WriteByte((byte)cards.Length);
        foreach (var card in cards) writer.WriteByte((byte)card);
    }

    private static DrillCard[] ReadCards(PacketReader reader, int min, int max)
    {
        int n = reader.ReadByte();
        if (n < min || n > max) throw new InvalidDataException("Invalid card count.");
        var cards = new DrillCard[n];
        for (int i = 0; i < n; ++i)
        {
            cards[i] = (DrillCard)reader.ReadByte();
            if (!Enum.IsDefined(cards[i].Base())) throw new InvalidDataException("Unexpected card.");
        }
        return cards;
    }

    public void Serialize(PacketWriter writer)
    {
        writer.WriteByte((byte)Kind);
        writer.WriteUInt(Step);
        writer.WriteULong(Session);
        if (Selecting) writer.WriteByte(Seconds);
        switch (Kind)
        {
            case DuelKind.Route:
                (Route ?? throw new InvalidDataException("Missing route")).Write(writer);
                return;
            case DuelKind.PotionUsed:
                writer.WriteByte(Slot);
                writer.WriteByte(Target);
                return;
            case DuelKind.Receipt:
                writer.WriteByte(Slot);
                writer.WriteByte(Target);
                writer.WriteByte(Bottle is Brew gained ? (byte)gained : byte.MaxValue);
                return;
            case DuelKind.Clock:
                writer.WriteByte(Seconds);
                writer.WriteByte(Paused ? (byte)1 : (byte)0);
                return;
            case DuelKind.Refresh:
                return;
            case DuelKind.Avatars:
                if (Options is not { Length: 1 or 2 }) throw new InvalidDataException("Invalid avatar count.");
                writer.WriteByte((byte)Options.Length);
                foreach (var option in Options) writer.WriteByte((byte)option);
                return;
            case DuelKind.Carry:
                writer.WriteByte((byte)Form!.Value);
                writer.WriteByte(Limit);
                WriteCards(writer, Draw, 1, 255);
                var selected = Indices ?? [];
                if (!ValidMarks(selected)) throw new InvalidDataException("Invalid carry snapshot.");
                writer.WriteByte((byte)selected.Length);
                foreach (byte slot in selected) writer.WriteByte(slot);
                return;
            case DuelKind.Reveal:
                writer.WriteByte((byte)Form!.Value);
                return;
            case DuelKind.Pick:
                writer.WriteByte(Slot);
                return;
            case DuelKind.Mark:
            case DuelKind.Lock:
                if (Indices is not { Length: <= 8 }) throw new InvalidDataException("Invalid carry count.");
                writer.WriteByte((byte)Indices.Length);
                foreach (byte slot in Indices) writer.WriteByte(slot);
                return;
            case DuelKind.Chest:
                writer.WriteString(Treasure!);
                writer.WriteInt(Gain);
                return;
            case DuelKind.ChestResult:
                writer.WriteInt(Gain);
                return;
        }
        if (Kind is DuelKind.Play or DuelKind.Resolved or DuelKind.Claim or DuelKind.Drink or DuelKind.Keep) writer.WriteByte(Slot);
        if (Kind is DuelKind.Play or DuelKind.Resolved)
        {
            writer.WriteByte(Target);
            writer.WriteByte(Payment);
            writer.WriteByte(Extra);
        }
        if (Kind is DuelKind.Claim or DuelKind.Drink) writer.WriteByte(Target);
        if (Kind is DuelKind.Reward or DuelKind.Library or DuelKind.Turn)
        {
            if (Belt is { Length: > 3 }) throw new InvalidDataException("Potion capacity exceeded.");
            writer.WriteByte((byte)(Belt?.Length ?? 0));
            foreach (var b in Belt ?? []) writer.WriteByte((byte)b);
            writer.WriteInt(Gold);
            writer.WriteByte(Form is Avatar a ? (byte)a : byte.MaxValue);
        }
        if (Kind == DuelKind.Library)
        {
            WriteCards(writer, Draw, 1, 255);
            writer.WriteByte(checked((byte)(Relics?.Length ?? 0)));
            foreach (var relic in Relics ?? []) writer.WriteByte((byte)relic);
            return;
        }
        if (Kind == DuelKind.Reward)
        {
            writer.WriteByte(Bottle is Brew potion ? (byte)potion : byte.MaxValue);
            writer.WriteByte((byte)Visit);
            writer.WriteUShort(Playable);
            writer.WriteByte(Sold);
            writer.WriteInt(Gain);
            writer.WriteByte(Relic is WillRelic r ? (byte)r : byte.MaxValue);
            writer.WriteByte(Seconds);
            WriteCards(writer, Hand, 2, 4);
            WriteCards(writer, Draw, 1, 255);
            return;
        }
        if (Kind != DuelKind.Turn) return;
        if (Hand is not { Length: <= 10 } || Enemies is not { Length: >= 1 and <= 16 })
            throw new InvalidDataException("Invalid drill frame.");
        writer.WriteInt(Round);
        writer.WriteByte(Energy);
        writer.WriteByte(Seconds);
        writer.WriteByte(Legacies);
        writer.WriteByte(Discount ? (byte)1 : (byte)0);
        writer.WriteUShort(KeepOptions);
        writer.WriteUShort(Retained);
        writer.WriteInt(Pressure);
        writer.WriteByte(Attacks);
        writer.WriteByte(Skills);
        writer.WriteUShort(Playable);
        writer.WriteByte(Shuffled ? (byte)1 : (byte)0);
        WriteCards(writer, Hand, 0, 10);
        WriteCards(writer, Draw, 0, 255);
        WriteCards(writer, Discard, 0, 255);
        WriteCards(writer, Exhaust, 0, 255);
        WriteCards(writer, Deck ?? [], 0, 255);
        writer.WriteInt(Climber.Hp);
        writer.WriteInt(Climber.MaxHp);
        writer.WriteInt(Climber.Block);
        writer.WriteInt(Climber.Energy);
        writer.WriteByte((byte)Enemies.Length);
        foreach (var e in Enemies)
        {
            writer.WriteUShort(e.Intent.Icons);
            writer.WriteString(e.Intent.Amount ?? "");
            writer.WriteString(e.Name);
            writer.WriteInt(e.Hp);
            writer.WriteInt(e.Block);
            writer.WriteInt(e.Strength);
            writer.WriteInt(e.Weak);
            writer.WriteInt(e.Vulnerable);
            writer.WriteByte((byte)((e.Primary ? 1 : 0) | (e.Protected ? 2 : 0)));
        }
    }

    private readonly bool ValidMarks(byte[] indices)
    {
        var size = Draw?.Length ?? 0;
        return indices.Length <= Limit && indices.Distinct().Count() == indices.Length && indices.All(i => i < size);
    }

    public void Deserialize(PacketReader reader)
    {
        this = default;
        Kind = (DuelKind)reader.ReadByte();
        if (!Enum.IsDefined(Kind)) throw new InvalidDataException("Unknown duel packet.");
        Step = reader.ReadUInt();
        Session = reader.ReadULong();
        if (Selecting) Seconds = reader.ReadByte();
        static Avatar ReadAvatar(PacketReader input)
        {
            var option = (Avatar)input.ReadByte();
            return Enum.IsDefined(option) ? option : throw new InvalidDataException("Unknown avatar.");
        }
        switch (Kind)
        {
            case DuelKind.Refresh:
                return;
            case DuelKind.Route:
                Route = RouteView.Read(reader);
                return;
            case DuelKind.PotionUsed:
                Slot = reader.ReadByte();
                Target = reader.ReadByte();
                if (Slot >= 3 || Target >= 16) throw new InvalidDataException("Invalid potion effect.");
                return;
            case DuelKind.Receipt:
                Slot = reader.ReadByte();
                Target = reader.ReadByte();
                byte gained = reader.ReadByte();
                if (Slot > WillRun.Stop.Power || (Slot == WillRun.Stop.Potion
                    ? !Enum.IsDefined((Brew)gained) : gained != byte.MaxValue))
                    throw new InvalidDataException("Invalid receipt.");
                if (gained != byte.MaxValue) Bottle = (Brew)gained;
                return;
            case DuelKind.Clock:
                Seconds = reader.ReadByte();
                Paused = reader.ReadByte() switch
                {
                    0 => false, 1 => true, _ => throw new InvalidDataException("Invalid clock state.")
                };
                return;
            case DuelKind.Avatars:
                byte n = reader.ReadByte();
                if (n is not (1 or 2)) throw new InvalidDataException("Invalid avatar count.");
                Options = new Avatar[n];
                for (int i = 0; i < n; i++) Options[i] = ReadAvatar(reader);
                if (Options.Distinct().Count() != n) throw new InvalidDataException("Duplicate avatar.");
                return;
            case DuelKind.Carry:
                Form = ReadAvatar(reader);
                Limit = reader.ReadByte();
                if (Limit is not (5 or 8)) throw new InvalidDataException("Invalid carry limit.");
                Draw = ReadCards(reader, 1, 255);
                int marks = reader.ReadByte();
                if (marks > Limit) throw new InvalidDataException("Invalid carry count.");
                Indices = new byte[marks];
                for (int i = 0; i < marks; ++i) Indices[i] = reader.ReadByte();
                if (!ValidMarks(Indices)) throw new InvalidDataException("Invalid carry snapshot.");
                return;
            case DuelKind.Reveal:
                Form = ReadAvatar(reader);
                return;
            case DuelKind.Pick:
                Slot = reader.ReadByte();
                return;
            case DuelKind.Mark:
            case DuelKind.Lock:
                int length = reader.ReadByte();
                if (length > 8) throw new InvalidDataException("Invalid carry count.");
                Indices = new byte[length];
                for (int i = 0; i < length; i++) Indices[i] = reader.ReadByte();
                return;
            case DuelKind.Chest:
                Treasure = reader.ReadString();
                if (Treasure.Length is 0 or > 128) throw new InvalidDataException("Invalid relic.");
                Gain = reader.ReadInt();
                return;
            case DuelKind.ChestResult:
                Gain = reader.ReadInt();
                return;
        }
        if (Kind is DuelKind.Play or DuelKind.Resolved or DuelKind.Claim or DuelKind.Drink or DuelKind.Keep) Slot = reader.ReadByte();
        if (Kind is DuelKind.Play or DuelKind.Resolved)
        {
            Target = reader.ReadByte();
            Payment = reader.ReadByte();
            Extra = reader.ReadByte();
        }
        if (Kind is DuelKind.Claim or DuelKind.Drink) Target = reader.ReadByte();
        if (Kind is DuelKind.Reward or DuelKind.Library or DuelKind.Turn)
        {
            int size = reader.ReadByte();
            if (size > 3) throw new InvalidDataException("Potion capacity exceeded.");
            Belt = new Brew[size];
            for (int i = 0; i < size; i++)
            {
                Belt[i] = (Brew)reader.ReadByte();
                if (!Enum.IsDefined(Belt[i])) throw new InvalidDataException("Unknown potion.");
            }
            Gold = reader.ReadInt();
            byte avatar = reader.ReadByte();
            if (avatar != byte.MaxValue)
            {
                if (!Enum.IsDefined((Avatar)avatar)) throw new InvalidDataException("Unknown avatar.");
                Form = (Avatar)avatar;
            }
        }
        if (Kind == DuelKind.Library)
        {
            Draw = ReadCards(reader, 1, 255);
            Relics = new WillRelic[reader.ReadByte()];
            for (int i = 0; i < Relics.Length; i++)
            {
                Relics[i] = (WillRelic)reader.ReadByte();
                if (!Enum.IsDefined(Relics[i])) throw new InvalidDataException("Unknown relic.");
            }
            return;
        }
        if (Kind == DuelKind.Reward)
        {
            byte potion = reader.ReadByte();
            if (potion != byte.MaxValue)
            {
                if (!Enum.IsDefined((Brew)potion)) throw new InvalidDataException("Unknown potion.");
                Bottle = (Brew)potion;
            }
            Visit = (Visit)reader.ReadByte();
            if (!Enum.IsDefined(Visit)) throw new InvalidDataException("Unknown choice.");
            Playable = reader.ReadUShort();
            Sold = reader.ReadByte();
            Gain = reader.ReadInt();
            byte relic = reader.ReadByte();
            if (relic != byte.MaxValue)
            {
                if (!Enum.IsDefined((WillRelic)relic)) throw new InvalidDataException("Unknown relic.");
                Relic = (WillRelic)relic;
            }
            Seconds = reader.ReadByte();
            int n = Visit switch { Visit.Rest => 2, Visit.Merchant => 4, _ => 3 };
            Hand = ReadCards(reader, n, n);
            Draw = ReadCards(reader, 1, 255);
            return;
        }
        if (Kind != DuelKind.Turn) return;
        Round = reader.ReadInt();
        Energy = reader.ReadByte();
        Seconds = reader.ReadByte();
        Legacies = reader.ReadByte();
        Discount = reader.ReadByte() != 0;
        KeepOptions = reader.ReadUShort();
        Retained = reader.ReadUShort();
        Pressure = reader.ReadInt();
        Attacks = reader.ReadByte();
        Skills = reader.ReadByte();
        Playable = reader.ReadUShort();
        Shuffled = reader.ReadByte() != 0;
        Hand = ReadCards(reader, 0, 10);
        if ((KeepOptions | Retained | Playable) >= (1 << Hand.Length) || (KeepOptions & Retained) != 0)
            throw new InvalidDataException("Invalid hand slots.");
        Draw = ReadCards(reader, 0, 255);
        Discard = ReadCards(reader, 0, 255);
        Exhaust = ReadCards(reader, 0, 255);
        Deck = ReadCards(reader, 0, 255);
        Climber = new(reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
        var count = reader.ReadByte();
        if (count is < 1 or > 16) throw new InvalidDataException("Invalid target count.");
        Enemies = new EnemyView[count];
        for (int i = 0; i < count; ++i)
        {
            ushort icons = reader.ReadUShort();
            string amount = reader.ReadString();
            if (amount.Length > 16) throw new InvalidDataException("Invalid intent label.");
            var enemy = new EnemyView(reader.ReadString(), reader.ReadInt(), reader.ReadInt(),
                reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
            byte flags = reader.ReadByte();
            Enemies[i] = enemy with { Intent = new IntentView(icons, amount.Length == 0 ? null : amount), Primary = (flags & 1) != 0, Protected = (flags & 2) != 0 };
        }
    }
}
