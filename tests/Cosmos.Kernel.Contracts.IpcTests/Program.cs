using System;
using Cosmos.Kernel.Contracts.Ipc;

internal static class Program
{
    private static int s_checks;

    private static void Check(bool condition, string description)
    {
        s_checks++;
        if (!condition)
        {
            throw new InvalidOperationException("IPC frame contract FAILED: " + description);
        }
    }

    private static void Reject(byte[] source, int changedOffset, byte changedValue, string name)
    {
        byte[] modified = (byte[])source.Clone();
        modified[changedOffset] = changedValue;
        Check(!IpcFrameCodec.TryRead(modified, out _), name);
    }

    private static int Main()
    {
        try
        {
            byte[] payload = { 1, 2, 3, 4, 5 };
            byte[] frame = new byte[IpcFrameCodec.HeaderLength + payload.Length];
            Check(IpcFrameCodec.TryWrite(frame, 7, 0x123456789ABCDEF0UL, payload, out int written), "encode");
            Check(written == frame.Length, "encoded length");
            Check(IpcFrameCodec.TryRead(frame, out IpcFrameHeader header), "decode");
            Check(header.Operation == 7, "operation roundtrip");
            Check(header.CorrelationId == 0x123456789ABCDEF0UL, "correlation roundtrip");
            Check(header.PayloadLength == payload.Length, "payload length roundtrip");
            Check(frame.AsSpan(IpcFrameCodec.HeaderLength).SequenceEqual(payload), "payload roundtrip");
            Check(frame[0] == (byte)'C' && frame[1] == (byte)'I' && frame[2] == (byte)'P' && frame[3] == (byte)'C', "magic bytes");
            Check(frame[4] == 1 && frame[5] == 0, "little endian version");
            Check(frame[16] == 0xF0 && frame[23] == 0x12, "little endian correlation");

            Check(!IpcFrameCodec.TryRead(ReadOnlySpan<byte>.Empty, out _), "empty rejected");
            Check(!IpcFrameCodec.TryRead(frame.AsSpan(0, IpcFrameCodec.HeaderLength - 1), out _), "partial header rejected");
            Check(!IpcFrameCodec.TryRead(frame.AsSpan(0, frame.Length - 1), out _), "partial body rejected");
            byte[] appended = new byte[frame.Length + 1];
            frame.CopyTo(appended, 0);
            Check(!IpcFrameCodec.TryRead(appended, out _), "trailing bytes rejected");
            Reject(frame, 0, 0, "incorrect magic rejected");
            Reject(frame, 4, 2, "future version rejected");
            Reject(frame, 6, 1, "unsupported flags rejected");
            Reject(frame, 8, 0, "reserved operation rejected");
            Reject(frame, 12, 0xFF, "payload length mismatch rejected");
            Reject(frame, 15, 0xFF, "oversized payload rejected");

            byte[] small = new byte[IpcFrameCodec.HeaderLength + payload.Length - 1];
            Array.Fill(small, (byte)0xA5);
            Check(!IpcFrameCodec.TryWrite(small, 7, 1, payload, out int tooSmallWritten) && tooSmallWritten == 0, "small destination rejected");
            Check(small[0] == 0xA5 && small[^1] == 0xA5, "failed write leaves destination unchanged");
            Check(!IpcFrameCodec.TryWrite(frame, 0, 1, payload, out _), "reserved opcode rejected at write");

            byte[] emptyFrame = new byte[IpcFrameCodec.HeaderLength];
            Check(IpcFrameCodec.TryWrite(emptyFrame, 1, 0, ReadOnlySpan<byte>.Empty, out int emptyWritten) && emptyWritten == emptyFrame.Length, "empty payload encode");
            Check(IpcFrameCodec.TryRead(emptyFrame, out IpcFrameHeader emptyHeader) && emptyHeader.PayloadLength == 0, "empty payload decode");

            byte[] maxPayload = new byte[IpcFrameCodec.MaxPayloadLength];
            maxPayload[0] = 0x33;
            maxPayload[^1] = 0x77;
            byte[] maxFrame = new byte[IpcFrameCodec.HeaderLength + maxPayload.Length];
            Check(IpcFrameCodec.TryWrite(maxFrame, uint.MaxValue, ulong.MaxValue, maxPayload, out int maxWritten) && maxWritten == maxFrame.Length, "max payload encode");
            Check(IpcFrameCodec.TryRead(maxFrame, out IpcFrameHeader maxHeader) && maxHeader.PayloadLength == IpcFrameCodec.MaxPayloadLength, "max payload decode");
            Check(maxFrame[^1] == 0x77, "max payload last byte");
            byte[] hugePayload = new byte[IpcFrameCodec.MaxPayloadLength + 1];
            Check(!IpcFrameCodec.TryWrite(new byte[IpcFrameCodec.HeaderLength + hugePayload.Length], 1, 0, hugePayload, out _), "oversize writer rejected");
            Check(!IpcFrameCodec.TryRead(new byte[IpcFrameCodec.HeaderLength + IpcFrameCodec.MaxPayloadLength + 1], out _), "oversize reader rejected");

            bool constructorRejected = false;
            try { _ = new IpcFrameHeader(0, 0, 0); }
            catch (ArgumentOutOfRangeException) { constructorRejected = true; }
            Check(constructorRejected, "header constructor rejects reserved opcode");
            constructorRejected = false;
            try { _ = new IpcFrameHeader(1, 0, IpcFrameCodec.MaxPayloadLength + 1); }
            catch (ArgumentOutOfRangeException) { constructorRejected = true; }
            Check(constructorRejected, "header constructor rejects large payload");

            Console.WriteLine("PASS: " + s_checks + " IPC frame contract checks.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.ToString());
            return 1;
        }
    }
}
