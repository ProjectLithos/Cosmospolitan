using System;
using Cosmos.Kernel.Contracts.Ipc;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    internal enum MessageAction
    {
        Send, Reply, Call, Incoming, Echo, Receive, Peek, Stats, Clear,
    }

    // Only worker zero touches its own inbox. Commands enter through the same
    // nonblocking process gate as ping and stop. A reverse call sees Busy
    // instead of waiting in a circular chain of process locks.
    private sealed class Inbox
    {
        internal BoundedIpcMailbox Queue { get; } = new(1);
        internal ulong LastSender { get; set; }
        internal ulong LastId { get; set; }
        internal ulong NextId { get; set; }
        internal ulong Sent { get; set; }
        internal ulong Delivered { get; set; }
        internal ulong Calls { get; set; }
    }

    internal sealed class MessageJob
    {
        internal MessageAction Action { get; init; }
        internal byte[] Bytes { get; set; } = Array.Empty<byte>();
        internal ulong Peer { get; set; }
        internal ulong Id { get; set; }
        internal uint Status { get; set; }
        internal int Length { get; set; }
        internal bool IsReply { get; set; }
        internal ulong QueuedBytes { get; set; }
        internal ulong Sent { get; set; }
        internal ulong Delivered { get; set; }
        internal ulong Calls { get; set; }
    }

    internal static uint RunMessage(ulong pid, MessageJob job)
    {
        ProcessRecord? process = SchedulerManager.FindProcess(pid);
        if (process == null || process.Workers is not ProcessRecord.Channel[] workers)
        {
            return 22;
        }

        if (!process.TryAcquire())
        {
            return 21;
        }

        try
        {
            if (process.StopRequested)
            {
                return 22;
            }

            ProcessRecord.Channel channel = workers[0];
            channel.Work = job;
            channel.Wake.Signal();
            // A forwarding worker waits for one receiver. The receiver never
            // forwards again. Timeouts quarantine this process before reuse.
            uint timeout = job.Action is MessageAction.Incoming or MessageAction.Echo ? 3000u : 10000u;
            if (!channel.Reply.Wait(timeout) || channel.Status != 1 || job.Status == 0)
            {
                Shutdown(process);
                return 11;
            }

            return job.Status;
        }
        finally
        {
            process.Release();
        }
    }

    private static uint ExecuteMessage(ProcessRecord process, Inbox box, MessageJob job)
    {
        switch (job.Action)
        {
            case MessageAction.Stats:
                job.Length = box.Queue.Count;
                job.QueuedBytes = box.Queue.PayloadBytes;
                job.Sent = box.Sent;
                job.Delivered = box.Delivered;
                job.Calls = box.Calls;
                return 1;
            case MessageAction.Clear:
                job.Length = box.Queue.Count;
                box.Queue.Clear();
                box.LastSender = box.LastId = 0;
                return 1;
            case MessageAction.Peek:
            case MessageAction.Receive:
                return ReadMessage(box, job);
            case MessageAction.Incoming:
                return box.Queue.TryEnqueue(job.Peer, job.Bytes) switch
                {
                    IpcEnqueueStatus.Accepted => 1u,
                    IpcEnqueueStatus.Full => 34u,
                    _ => 33u,
                };
            case MessageAction.Echo:
                if (!IpcFrameCodec.TryRead(job.Bytes, out IpcFrameHeader request) ||
                    request.Operation != 3 || request.CorrelationId == 0 || job.Peer == 0)
                {
                    return 33;
                }

                byte[] answer = new byte[job.Bytes.Length];
                if (!IpcFrameCodec.TryWrite(answer, 4, request.CorrelationId,
                    job.Bytes.AsSpan(IpcFrameCodec.HeaderLength), out _))
                {
                    return 33;
                }

                job.Bytes = answer;
                job.Peer = process.Id;
                return 1;
            default:
                return ForwardMessage(process, box, job);
        }
    }

    private static uint ReadMessage(Inbox box, MessageJob job)
    {
        if (!box.Queue.TryPeek(out IpcFrameHeader header, out ulong sender))
        {
            return 30;
        }

        job.Id = header.CorrelationId;
        job.Peer = sender;
        job.IsReply = header.Operation == 2;
        int available = job.Length;
        job.Length = (int)header.PayloadLength;
        if (available < job.Length)
        {
            return 31;
        }

        // Allocate before dequeue. An allocation failure leaves the frame pending.
        if (job.Action == MessageAction.Peek)
        {
            return 1;
        }

        byte[] frame = new byte[IpcFrameCodec.HeaderLength + job.Length];
        if (!box.Queue.TryDequeue(frame, out int used, out ulong actual) ||
            actual != sender || used != frame.Length)
        {
            return 33;
        }

        job.Bytes = frame;
        box.Delivered++;
        if (!job.IsReply)
        {
            box.LastSender = sender;
            box.LastId = job.Id;
        }

        return 1;
    }

    private static uint ForwardMessage(ProcessRecord process, Inbox box, MessageJob job)
    {
        bool reply = job.Action == MessageAction.Reply;
        bool call = job.Action == MessageAction.Call;
        if (reply)
        {
            if (box.LastSender == 0)
            {
                return 32;
            }

            job.Peer = box.LastSender;
            job.Id = box.LastId;
        }
        else
        {
            if (box.NextId == ulong.MaxValue)
            {
                return 34;
            }

            job.Id = ++box.NextId;
        }

        if (job.Bytes.Length > Array.MaxLength - IpcFrameCodec.HeaderLength)
        {
            return 34;
        }

        uint opcode = 1;
        if (reply)
        {
            opcode = 2;
        }
        else if (call)
        {
            opcode = 3;
        }

        byte[] frame = new byte[IpcFrameCodec.HeaderLength + job.Bytes.Length];
        if (!IpcFrameCodec.TryWrite(frame, opcode, job.Id, job.Bytes, out _))
        {
            return 33;
        }

        MessageJob inbound = new()
        {
            Action = call ? MessageAction.Echo : MessageAction.Incoming,
            Peer = process.Id,
            Bytes = frame,
        };
        uint status = job.Peer == process.Id
            ? ExecuteMessage(process, box, inbound)
            : RunMessage(job.Peer, inbound);
        if (status != 1)
        {
            return status;
        }

        if (call)
        {
            if (inbound.Peer != job.Peer || !IpcFrameCodec.TryRead(inbound.Bytes, out IpcFrameHeader response) ||
                response.Operation != 4 || response.CorrelationId != job.Id ||
                !inbound.Bytes.AsSpan(IpcFrameCodec.HeaderLength).SequenceEqual(job.Bytes))
            {
                return 33;
            }

            box.Calls++;
        }
        else
        {
            box.Sent++;
            if (reply)
            {
                box.LastSender = box.LastId = 0;
            }
        }

        return 1;
    }
}
