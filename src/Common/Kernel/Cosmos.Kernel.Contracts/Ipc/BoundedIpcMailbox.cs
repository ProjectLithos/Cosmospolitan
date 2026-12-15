using System;

namespace Cosmos.Kernel.Contracts.Ipc;

/// <summary>Distinguishes a full queue from an invalid or oversized frame.</summary>
public enum IpcEnqueueStatus
{
    /// <summary>The queue owns a copy.</summary>
    Accepted,
    /// <summary>The slot array cannot grow further.</summary>
    Full,
    /// <summary>The sender or frame is invalid.</summary>
    InvalidFrame,
}

/// <summary>
/// Growable, single-owner FIFO. The legacy type name is kept for existing callers.
/// Callers serialize access and supply the trusted sender identity. Only used
/// slots own payload buffers. A failed read leaves the head in place.
/// </summary>
public sealed class BoundedIpcMailbox
{
    private struct Item
    {
        internal byte[]? Frame { get; set; }
        internal ulong Sender { get; set; }
    }

    private Item[] _slots;
    private int _head;
    private int _count;

    /// <summary>Current allocated slot count.</summary>
    public int Capacity => _slots.Length;

    /// <summary>Pending frames.</summary>
    public int Count => _count;

    /// <summary>Bytes of queued payload, excluding headers.</summary>
    public ulong PayloadBytes { get; private set; }

    /// <summary>Initial metadata storage. Frames are allocated on demand.</summary>
    public BoundedIpcMailbox(int capacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _slots = new Item[capacity];
    }

    private int Index(int offset) => (int)(((long)_head + offset) % Capacity);

    /// <summary>Copy one valid frame and preserve FIFO order across growth.</summary>
    public IpcEnqueueStatus TryEnqueue(ulong authenticatedSenderId, ReadOnlySpan<byte> frame)
    {
        if (authenticatedSenderId == 0 || !IpcFrameCodec.TryRead(frame, out IpcFrameHeader header))
        {
            return IpcEnqueueStatus.InvalidFrame;
        }

        if (_count == Capacity)
        {
            int size = (int)Math.Min((long)Array.MaxLength, Capacity + Math.Max(1L, Capacity / 2L));
            if (size <= Capacity)
            {
                return IpcEnqueueStatus.Full;
            }

            Item[] larger = new Item[size];
            for (int i = 0; i < _count; i++)
            {
                larger[i] = _slots[Index(i)];
            }

            _slots = larger;
            _head = 0;
        }

        _slots[Index(_count)] = new Item { Frame = frame.ToArray(), Sender = authenticatedSenderId };
        _count++;
        PayloadBytes += header.PayloadLength;
        return IpcEnqueueStatus.Accepted;
    }

    /// <summary>Inspect the next frame without consuming it.</summary>
    public bool TryPeek(out IpcFrameHeader header, out ulong senderId)
    {
        header = default;
        senderId = 0;
        if (_count == 0 || !IpcFrameCodec.TryRead(_slots[_head].Frame!, out header))
        {
            return false;
        }

        senderId = _slots[_head].Sender;
        return true;
    }

    /// <summary>Copy a whole frame and wipe the queue's copy after delivery.</summary>
    public bool TryDequeue(Span<byte> destination, out int written, out ulong senderId)
    {
        written = 0;
        senderId = 0;
        if (_count == 0 || _slots[_head].Frame is not byte[] frame || destination.Length < frame.Length)
        {
            return false;
        }

        written = frame.Length;
        senderId = _slots[_head].Sender;
        frame.AsSpan().CopyTo(destination);
        RemoveHead();
        return true;
    }

    private void RemoveHead()
    {
        byte[] frame = _slots[_head].Frame!;
        PayloadBytes -= (ulong)(frame.Length - IpcFrameCodec.HeaderLength);
        Array.Clear(frame, 0, frame.Length);
        _slots[_head] = default;
        _head = Index(1);
        _count--;
    }

    /// <summary>Wipe undelivered messages and release their buffers.</summary>
    public void Clear()
    {
        while (_count != 0)
        {
            RemoveHead();
        }

        _head = 0;
    }
}
