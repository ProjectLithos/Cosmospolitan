using System;

namespace Cosmos.Kernel.Contracts.Ipc;

/// <summary>Distinguishes a full queue from an invalid or oversized frame.</summary>
public enum IpcEnqueueStatus
{
    Accepted,
    Full,
    InvalidFrame,
}

/// <summary>
/// An owned in-memory FIFO for future service-host IPC. Every message is
/// copied into its own preallocated slot, preventing a sender from modifying
/// queued bytes. Sender IDs are metadata supplied by a TRUSTED future kernel
/// dispatcher, not authenticated by this class. This class is not thread-safe,
/// does not connect processes, and provides no security boundary by itself.
/// </summary>
public sealed class BoundedIpcMailbox
{
    private readonly byte[][] _slots;
    private readonly int[] _lengths;
    private readonly ulong[] _senders;
    private int _head;
    private int _count;

    public int Capacity => _slots.Length;
    public int Count => _count;

    /// <summary>
    /// Preallocate each bounded message slot. The owning service must enforce
    /// a memory budget before creating mailboxes.
    /// </summary>
    public BoundedIpcMailbox(int capacity)
    {
        if (capacity < 1 || capacity > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        _slots = new byte[capacity][];
        _lengths = new int[capacity];
        _senders = new ulong[capacity];
        for (int i = 0; i < capacity; i++)
        {
            _slots[i] = new byte[IpcFrameCodec.HeaderLength + IpcFrameCodec.MaxPayloadLength];
        }
    }

    /// <summary>
    /// Validate a complete frame before copying it into the mailbox. The
    /// authenticatedSenderId argument MUST be provided by a trusted caller.
    /// </summary>
    public IpcEnqueueStatus TryEnqueue(ulong authenticatedSenderId, ReadOnlySpan<byte> frame)
    {
        if (!IpcFrameCodec.TryRead(frame, out _))
        {
            return IpcEnqueueStatus.InvalidFrame;
        }
        if (_count == Capacity)
        {
            return IpcEnqueueStatus.Full;
        }
        int slot = (_head + _count) % Capacity;
        frame.CopyTo(_slots[slot]);
        _lengths[slot] = frame.Length;
        _senders[slot] = authenticatedSenderId;
        _count++;
        return IpcEnqueueStatus.Accepted;
    }

    /// <summary>
    /// Copy the oldest message to an owned output buffer. A short output
    /// buffer does not dequeue or truncate the pending frame.
    /// </summary>
    public bool TryDequeue(Span<byte> destination, out int written, out ulong senderId)
    {
        written = 0;
        senderId = 0;
        if (_count == 0 || destination.Length < _lengths[_head])
        {
            return false;
        }
        written = _lengths[_head];
        senderId = _senders[_head];
        _slots[_head].AsSpan(0, written).CopyTo(destination);
        // Clear both metadata and payload so future services do not retain
        // unconsumed previous-message data in their queue buffers.
        Array.Clear(_slots[_head], 0, written);
        _lengths[_head] = 0;
        _senders[_head] = 0;
        _head = (_head + 1) % Capacity;
        _count--;
        return true;
    }

    public void Clear()
    {
        for (int i = 0; i < Capacity; i++)
        {
            Array.Clear(_slots[i], 0, _lengths[i]);
            _lengths[i] = 0;
            _senders[i] = 0;
        }
        _head = 0;
        _count = 0;
    }
}
