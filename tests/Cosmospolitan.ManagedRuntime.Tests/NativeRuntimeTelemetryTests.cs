// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using Cosmos.Kernel.Core.Runtime;

internal static class NativeRuntimeTelemetryTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Shared runtime event ring: " + message);
        }
    }

    internal static void Run()
    {
        long before = NativeRuntimeEventTelemetry.LatestSequence;
        NativeRuntimeEventTelemetry.Record(NativeRuntimeEventKind.ContentionLockCreated,
            17, (IntPtr)0x1234, (IntPtr)0x5678, "runtime-reuse-test", 3);
        long created = before + 1;
        Require(NativeRuntimeEventTelemetry.LatestSequence == created &&
            NativeRuntimeEventTelemetry.TryRead(created, out NativeRuntimeEventRecord entry) &&
            entry.Sequence == created && entry.Kind == NativeRuntimeEventKind.ContentionLockCreated &&
            entry.EventId == 17 && entry.LockOrHandle == (IntPtr)0x1234 &&
            entry.DeclaringType == (IntPtr)0x5678 && entry.MethodName == "runtime-reuse-test" &&
            entry.LockLevel == 3 && entry.WorkerMinimum == 0 && entry.IoMaximum == 0,
            "publication and exact arguments");

        NativeRuntimeEventTelemetry.RecordThreadPool(1, 8, 2, 16);
        Require(NativeRuntimeEventTelemetry.TryRead(created + 1, out NativeRuntimeEventRecord pool) &&
            pool.Kind == NativeRuntimeEventKind.ThreadPoolMinMaxThreads &&
            pool.WorkerMinimum == 1 && pool.WorkerMaximum == 8 && pool.IoMinimum == 2 &&
            pool.IoMaximum == 16 && pool.LockOrHandle == IntPtr.Zero && pool.MethodName is null,
            "thread pool record");

        // Cross the real 256-slot ring boundary and verify that stale records are refused,
        // valid boundary records are readable, and recycled slots clear unrelated fields.
        for (int i = 0; i < 256; i++)
        {
            NativeRuntimeEventTelemetry.Record(NativeRuntimeEventKind.WaitHandleStart,
                i, (IntPtr)(i + 1), IntPtr.Zero, null, 0);
        }

        long latest = NativeRuntimeEventTelemetry.LatestSequence;
        Require(latest == created + 257 &&
            !NativeRuntimeEventTelemetry.TryRead(created, out _) &&
            !NativeRuntimeEventTelemetry.TryRead(created + 1, out _) &&
            !NativeRuntimeEventTelemetry.TryRead(0, out _) &&
            !NativeRuntimeEventTelemetry.TryRead(latest + 1, out _), "reject overwritten and invalid sequences");
        Require(NativeRuntimeEventTelemetry.TryRead(latest - 255, out NativeRuntimeEventRecord oldest) &&
            oldest.EventId == 0 && oldest.LockOrHandle == (IntPtr)1 &&
            NativeRuntimeEventTelemetry.TryRead(latest, out NativeRuntimeEventRecord newest) &&
            newest.Kind == NativeRuntimeEventKind.WaitHandleStart && newest.EventId == 255 &&
            newest.LockOrHandle == (IntPtr)256 && newest.MethodName is null &&
            newest.DeclaringType == IntPtr.Zero && newest.WorkerMinimum == 0 && newest.IoMaximum == 0,
            "retained range and recycled slot payload");
    }
}
