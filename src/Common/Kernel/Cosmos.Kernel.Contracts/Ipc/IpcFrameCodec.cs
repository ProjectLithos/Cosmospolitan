using System;
using System.Buffers.Binary;

namespace Cosmos.Kernel.Contracts.Ipc;

/// <summary>
/// Architecture-neutral, little-endian frame description for future isolated
/// service IPC. This is a serialization contract, NOT a syscall, service host,
/// capability grant, or proof of process/address-space isolation.
/// The transport must supply authenticated sender identity independently;
/// never trust identity or permissions conveyed by a frame payload.
/// </summary>
public readonly struct IpcFrameHeader
{
    /// <summary>Operation assigned by the receiving service. Zero is reserved.</summary>
    public uint Operation { get; }

    /// <summary>Optional request/reply association; zero is allowed.</summary>
    public ulong CorrelationId { get; }

    /// <summary>Length of the message body, in bytes.</summary>
    public uint PayloadLength { get; }

    /// <summary>Create a checked IPC frame header.</summary>
    public IpcFrameHeader(uint operation, ulong correlationId, uint payloadLength)
    {
        if (operation == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }
        if (payloadLength > IpcFrameCodec.MaxPayloadLength)
        {
            throw new ArgumentOutOfRangeException(nameof(payloadLength));
        }

        Operation = operation;
        CorrelationId = correlationId;
        PayloadLength = payloadLength;
    }
}

/// <summary>
/// Deterministic little-endian encoder/decoder. Does not allocate, block,
/// poll, trust a sender identity, or copy from an unchecked pointer.
/// Future syscall code must first validate/copy user buffers into kernel-owned
/// memory before using this codec; the codec itself cannot validate mappings.
/// </summary>
public static class IpcFrameCodec
{
    /// <summary>Fixed encoded header size: magic(4), version(2), flags(2), operation(4), length(4), correlation(8).</summary>
    public const int HeaderLength = 24;

    /// <summary>Maximum accepted payload size for version 1 (64 KiB).</summary>
    public const int MaxPayloadLength = 65536;

    /// <summary>Current wire protocol version.</summary>
    public const ushort CurrentVersion = 1;

    // Encoded bytes are 'C', 'I', 'P', 'C'.
    private const uint Magic = 0x43504943;

    /// <summary>
    /// Write a complete frame, returning false if input is invalid or the
    /// output span is too small. On failure no bytes are written.
    /// </summary>
    public static bool TryWrite(
        Span<byte> destination,
        uint operation,
        ulong correlationId,
        ReadOnlySpan<byte> payload,
        out int written)
    {
        written = 0;
        if (operation == 0 || payload.Length > MaxPayloadLength ||
            destination.Length < HeaderLength + payload.Length)
        {
            return false;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), 0); // flags reserved; always zero
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), operation);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(12, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(16, 8), correlationId);
        payload.CopyTo(destination.Slice(HeaderLength, payload.Length));
        written = HeaderLength + payload.Length;
        return true;
    }

    /// <summary>
    /// Read exactly one complete frame. Rejects truncated frames, appended
    /// bytes, unsupported versions/flags, reserved operations, and oversize
    /// payloads. Caller can read the body via frame.Slice(HeaderLength).
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> frame, out IpcFrameHeader header)
    {
        header = default;
        if (frame.Length < HeaderLength || frame.Length > HeaderLength + MaxPayloadLength)
        {
            return false;
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(0, 4)) != Magic ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(4, 2)) != CurrentVersion ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(6, 2)) != 0)
        {
            return false;
        }

        uint operation = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(8, 4));
        uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(12, 4));
        if (operation == 0 || payloadLength > MaxPayloadLength ||
            frame.Length != HeaderLength + (int)payloadLength)
        {
            return false;
        }

        ulong correlationId = BinaryPrimitives.ReadUInt64LittleEndian(frame.Slice(16, 8));
        header = new IpcFrameHeader(operation, correlationId, payloadLength);
        return true;
    }
}
