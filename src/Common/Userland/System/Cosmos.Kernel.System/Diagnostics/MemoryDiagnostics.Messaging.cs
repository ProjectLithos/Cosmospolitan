using System;
using Cosmos.Kernel.Contracts.Ipc;
using MessageAction = Cosmos.Kernel.System.Diagnostics.OfflineAddressSpace.MessageAction;
using MessageJob = Cosmos.Kernel.System.Diagnostics.OfflineAddressSpace.MessageJob;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    private static uint Submit(ulong source, ulong target, ReadOnlySpan<byte> payload, MessageAction action, out ulong id)
    {
        id = 0;
        if (payload.Length > Array.MaxLength - IpcFrameCodec.HeaderLength)
        {
            return 34;
        }

        MessageJob job = new() { Action = action, Peer = target, Bytes = payload.ToArray() };
        uint status = OfflineAddressSpace.RunMessage(source, job);
        id = job.Id;
        return status;
    }

    /// <summary>Queue a copied payload and return its sender-local ID.</summary>
    public static uint IpcSend(ulong source, ulong target, ReadOnlySpan<byte> payload, out ulong id)
    {
        return Submit(source, target, payload, MessageAction.Send, out id);
    }

    /// <summary>Verify a direct echo from the target without disturbing queued messages.</summary>
    public static uint IpcCall(ulong source, ulong target, ReadOnlySpan<byte> payload, out ulong id)
    {
        return Submit(source, target, payload, MessageAction.Call, out id);
    }

    /// <summary>Reply once to the latest received request, retaining its ID.</summary>
    public static uint IpcReply(ulong source, ReadOnlySpan<byte> payload, out ulong id)
    {
        return Submit(source, 0, payload, MessageAction.Reply, out id);
    }

    /// <summary>Peek metadata or read the oldest frame. A short buffer leaves the message pending.</summary>
    public static uint IpcRead(ulong pid, bool peek, Span<byte> buffer, out int length, out ulong sender, out ulong id, out bool reply)
    {
        MessageJob job = new()
        {
            Action = peek ? MessageAction.Peek : MessageAction.Receive,
            Length = peek ? int.MaxValue : buffer.Length,
        };
        uint status = OfflineAddressSpace.RunMessage(pid, job);
        length = status is 1 or 31 ? job.Length : 0;
        sender = job.Peer;
        id = job.Id;
        reply = job.IsReply;
        if (status == 1 && !peek)
        {
            job.Bytes.AsSpan(IpcFrameCodec.HeaderLength).CopyTo(buffer);
            Array.Clear(job.Bytes, 0, job.Bytes.Length);
        }

        return status;
    }

    /// <summary>Read the mailbox depth, pending bytes and lifetime counters.</summary>
    public static uint IpcStats(ulong pid, out int queued, out ulong bytes, out ulong sent, out ulong delivered, out ulong calls)
    {
        MessageJob job = new() { Action = MessageAction.Stats };
        uint status = OfflineAddressSpace.RunMessage(pid, job);
        queued = job.Length;
        bytes = job.QueuedBytes;
        sent = job.Sent;
        delivered = job.Delivered;
        calls = job.Calls;
        return status;
    }

    /// <summary>Clear queued frames and pending reply information.</summary>
    public static uint IpcClear(ulong pid, out int discarded)
    {
        MessageJob job = new() { Action = MessageAction.Clear };
        uint status = OfflineAddressSpace.RunMessage(pid, job);
        discarded = job.Length;
        return status;
    }
}
