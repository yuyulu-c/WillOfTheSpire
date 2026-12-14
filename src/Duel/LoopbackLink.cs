using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace WillOfTheSpire.Duel;

// Exercise both wire directions with the game's codec. No sockets, second account or
// references to the live hand/creatures are passed into the controller.
internal sealed class LoopbackLink
{
    private readonly ulong will;
    public TurnExchange Exchange { get; }

    public LoopbackLink(ulong will, Action<DuelMessage> receiveView)
    {
        this.will = will;
        Exchange = new TurnExchange(will, frame => receiveView(Transfer(frame)));
    }

    public void Submit(DuelMessage command) => Exchange.Receive(Transfer(command), will);

    private static DuelMessage Transfer(DuelMessage message)
    {
        var writer = new PacketWriter();
        message.Serialize(writer);
        var reader = new PacketReader();
        reader.Reset(writer.Buffer);
        var copy = new DuelMessage();
        copy.Deserialize(reader);
        if (reader.BitPosition != writer.BitPosition)
            throw new InvalidDataException("Duel packet size mismatch.");
        return copy;
    }
}
