using System.Buffers.Binary;
using System.Net.WebSockets;

namespace CloudberryKingdom.Online;

public static class MatchWire
{
    public const int Version = 1;
    public const int Slots = 4;
    public const int History = 480;
    private const int InputBytes = 5;
    private const int HeaderBytes = 6;
    public const int MaximumBytes = HeaderBytes + Slots * InputBytes + sizeof(uint);
    public const byte Input = 1;
    public const byte Frame = 2;

    public static byte[] EncodeInput(int sequence, MatchInput input)
    {
        var data = Header(Input, sequence, 0, InputBytes);
        WriteInput(data.AsSpan(HeaderBytes), input);
        return data;
    }

    public static byte[] EncodeFrame(int tick, MatchFrame frame)
    {
        var data = Header(Frame, tick, (byte)frame.ActiveSlots, Slots * InputBytes + sizeof(uint));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(HeaderBytes + Slots * InputBytes), frame.PreviousStateChecksum);
        for (int slot = 0; slot < Slots; slot++)
            WriteInput(data.AsSpan(HeaderBytes + slot * InputBytes), frame.Inputs[slot]);
        return data;
    }

    public static int Sequence(byte[] packet) => BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(1));
    public static int Slot(byte[] packet) => packet[5];
    public static void AssignSlot(byte[] packet, int slot) => packet[5] = (byte)slot;
    public static MatchInput ReadInput(byte[] packet) => ReadInput(packet.AsSpan(HeaderBytes));

    public static MatchFrame ReadFrame(byte[] packet)
    {
        var inputs = new MatchInput[Slots];
        for (int slot = 0; slot < Slots; slot++)
            inputs[slot] = ReadInput(packet.AsSpan(HeaderBytes + slot * InputBytes));
        return new MatchFrame(inputs, packet[5],
            BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(HeaderBytes + Slots * InputBytes)));
    }

    public static async Task<byte[]?> ReceiveAsync(WebSocket socket, CancellationToken cancel)
    {
        var data = new byte[MaximumBytes];
        int length = 0;
        while (length < data.Length)
        {
            var result = await socket.ReceiveAsync(data.AsMemory(length), cancel).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            if (result.MessageType != WebSocketMessageType.Binary)
                throw new InvalidDataException("Expected a binary gameplay message.");
            length += result.Count;
            if (!result.EndOfMessage)
                continue;
            if (length < HeaderBytes || Sequence(data) < 0 ||
                (data[0] == Input ? length != HeaderBytes + InputBytes :
                 data[0] != Frame || length != MaximumBytes || data[5] >= (1 << Slots)))
                throw new InvalidDataException("Invalid gameplay message.");
            return data[..length];
        }
        throw new InvalidDataException("Gameplay message is too large.");
    }

    private static byte[] Header(byte kind, int sequence, byte flags, int payload)
    {
        var bytes = new byte[HeaderBytes + payload];
        bytes[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1), sequence);
        bytes[5] = flags;
        return bytes;
    }

    private static void WriteInput(Span<byte> bytes, MatchInput input)
    {
        BinaryPrimitives.WriteInt16LittleEndian(bytes, input.X);
        BinaryPrimitives.WriteInt16LittleEndian(bytes[2..], input.Y);
        bytes[4] = input.Buttons;
    }

    private static MatchInput ReadInput(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadInt16LittleEndian(bytes),
        BinaryPrimitives.ReadInt16LittleEndian(bytes[2..]), bytes[4]);
}
