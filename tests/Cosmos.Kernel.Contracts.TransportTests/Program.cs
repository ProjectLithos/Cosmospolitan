using System;
using Cosmos.Kernel.Contracts.Ipc;

internal static class Program
{
    private static int s_checks;
    private static void Check(bool ok, string description)
    {
        s_checks++;
        if (!ok) { throw new InvalidOperationException("IPC mailbox FAILED: " + description); }
    }

    private static int Main()
    {
        try
        {
            BoundedIpcMailbox queue = new BoundedIpcMailbox(2);
            Check(queue.Capacity == 2 && queue.Count == 0, "empty state");
            byte[] frameA = new byte[32];
            byte[] frameB = new byte[29];
            Check(IpcFrameCodec.TryWrite(frameA, 1, 42, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, out int lenA), "frame A");
            Check(IpcFrameCodec.TryWrite(frameB, 2, 43, new byte[] { 10, 11, 12, 13, 14 }, out int lenB), "frame B");
            Check(lenA == 32 && lenB == 29, "frame lengths");
            Check(queue.TryEnqueue(123, frameA) == IpcEnqueueStatus.Accepted, "enqueue A");
            frameA[24] = 99;
            Check(queue.TryEnqueue(456, frameB) == IpcEnqueueStatus.Accepted, "enqueue B");
            Check(queue.Count == 2, "queue full");
            Check(queue.TryEnqueue(0, frameB) == IpcEnqueueStatus.InvalidFrame, "reject missing sender");
            Check(queue.TryEnqueue(789, new byte[] { 1, 2 }) == IpcEnqueueStatus.InvalidFrame, "invalid frame rejected even when full");
            byte[] tooSmall = new byte[31];
            Check(!queue.TryDequeue(tooSmall, out int shortCount, out ulong shortSender), "undersized destination");
            Check(shortCount == 0 && shortSender == 0 && queue.Count == 2, "undersized destination preserves queue");
            byte[] output = new byte[32];
            Check(queue.TryDequeue(output, out int received, out ulong sender), "dequeue A");
            Check(sender == 123 && received == lenA, "sender metadata A");
            Check(output[24] == 1, "sender mutation not reflected");
            Check(IpcFrameCodec.TryRead(output, out IpcFrameHeader a) && a.CorrelationId == 42, "frame A decodes");
            Check(queue.Count == 1, "one remaining");
            Check(queue.TryDequeue(output, out received, out sender), "dequeue B");
            Check(sender == 456 && received == lenB, "sender metadata B");
            Check(output[24] == 10 && output[28] == 14, "frame B payload");
            Check(!queue.TryDequeue(output, out _, out _), "empty dequeue");
            Check(queue.TryEnqueue(99, frameB) == IpcEnqueueStatus.Accepted, "ring wrap A");
            Check(queue.TryEnqueue(100, frameB) == IpcEnqueueStatus.Accepted, "ring wrap B");
            Check(queue.TryDequeue(output, out _, out sender) && sender == 99, "advance head");
            for (ulong i = 1; i <= 257; i++)
            {
                Check(queue.TryEnqueue(i, frameB) == IpcEnqueueStatus.Accepted, "grow while wrapped");
            }
            Check(queue.Count == 258 && queue.PayloadBytes == 1290, "payload accounting");
            Check(queue.TryDequeue(output, out _, out sender) && sender == 100, "old head survives");
            for (ulong i = 1; i <= 257; i++)
            {
                Check(queue.TryPeek(out IpcFrameHeader h, out sender) && h.CorrelationId == 43 && sender == i, "peek");
                Check(queue.TryDequeue(output, out _, out sender) && sender == i, "FIFO after growth");
            }
            Check(queue.PayloadBytes == 0, "byte count reset");
            Check(queue.TryEnqueue(100, frameB) == IpcEnqueueStatus.Accepted, "pending before clear");
            queue.Clear();
            Check(queue.Count == 0, "clear");
            Check(queue.TryEnqueue(55, frameB) == IpcEnqueueStatus.Accepted, "reuse after clear");
            Check(queue.TryDequeue(output, out received, out sender) && sender == 55, "reuse metadata");
            bool badCapacity = false;
            try { _ = new BoundedIpcMailbox(0); }
            catch (ArgumentOutOfRangeException) { badCapacity = true; }
            Check(badCapacity, "reject capacity zero");
            Console.WriteLine("PASS: " + s_checks + " IPC transport tests.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
