// BSD-3-Clause. Scoped asynchronous parent/child diagnostic; not general spawn.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using System.IO;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.CPU;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    private Func<byte[]?>? _cabiReadSystemChild;

    private long DispatchCabiProcess(ProcessRecord parent, ApplicationHandles handles, ulong operation, ReadOnlySpan<ulong> request)
    {
        if (operation == CabiNumbers.CallProcessSpawn)
        {
            // Admit only the exact bounded CabiChild command and no stream
            // inheritance. Disk-backed execution uses the parent's private
            // trusted reader; the embedded regression remains separate.
            if ((_cabiShellLive ? request[3] < 42 || request[3] > 4096 : request[3] != 50) || !CabiZeroTail(request, 5) ||
                (request[2] >= request[4] ? request[2] - request[4] < 8 : request[4] - request[2] < request[3]))
            {
                return CabiNumbers.StatusInvalidArgument;
            }
            Span<byte> packet = stackalloc byte[(int)request[3]];
            Span<byte> output = stackalloc byte[8];
            if (!CopyCabiBuffer(request[2], packet, false) || !CabiWritable(request[4], output))
            {
                return CabiNumbers.StatusInvalidAddress;
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(packet) != request[3] ||
                BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(4)) != 1 ||
                BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(8)) != 0)
            {
                return CabiNumbers.StatusInvalidArgument;
            }
            ulong stdin = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(16));
            ulong stdout = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(24));
            ulong stderr = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(32));
            if (_cabiShellLive)
            {
                if (!handles.CanRead(stdin) || !handles.CanWrite(stdout) || !handles.CanWrite(stderr))
                { return CabiNumbers.StatusBadHandle; }
                // One installed external executable is admitted in this release;
                // it has no inherited stream requirements. Unknown names have
                // no embedded fallback. Only the exact one-argument packet runs.
                if (!packet.Slice(40).SequenceEqual("CabiChild\0"u8) &&
                    !packet.Slice(40).SequenceEqual("cabichild\0"u8))
                { return CabiNumbers.StatusNotFound; }
            }
            else if (stdin != 0 || stdout != 0 || stderr != 0 || !packet.Slice(40).SequenceEqual("CabiChild\0"u8))
            { return CabiNumbers.StatusInvalidArgument; }
            if (!handles.ReserveChild(out ulong childHandle, out ApplicationChild? child) || child == null)
            {
                return CabiNumbers.StatusResourceLimit;
            }
            bool published = false;
            bool queued = false;
            try
            {
                // The worker captures only its independent result object
                // and scalar parent identity, never the parent's root or stack.
                ulong parentId = parent.Id;
                Func<byte[]?>? readSystemChild = _cabiReadSystemChild;
                queued = KernelThread.TryQueueCabiWorker(() => RunCabiChild(parentId, child, readSystemChild));
                if (!queued)
                {
                    return CabiNumbers.StatusBusy;
                }
                BinaryPrimitives.WriteUInt64LittleEndian(output, childHandle);
                published = CopyCabiBuffer(request[4], output, true);
                Serial.WriteString("[CABI SPAWN] parent=" + parentId + " handle=" + childHandle +
                    " published=" + (published ? "yes" : "no") +
                    " source=" + (readSystemChild == null ? "embedded" : "System:/Command/CabiChild.elf") + "\n");
                return published ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
            }
            finally
            {
                // Release a queued worker even if publication failed. It
                // must not run an unobservable child on a failed spawn.
                if (queued) { child.DecideLaunch(published); }
                if (!published) { handles.Close(childHandle); }
            }
        }
        if (operation == CabiNumbers.CallProcessWait)
        {
            if (!CabiZeroTail(request, 6) || request[2] == 0 || request[3] != (_cabiShellLive ? ulong.MaxValue : 0UL))
            {
                return CabiNumbers.StatusInvalidArgument;
            }
            if (request[5] < 16) { return CabiNumbers.StatusBufferTooSmall; }
            ApplicationChild? child = handles.FindResult(request[2]);
            if (child == null) { return CabiNumbers.StatusBadHandle; }
            Span<byte> preflight = stackalloc byte[16];
            if (!CabiWritable(request[4], preflight)) { return CabiNumbers.StatusInvalidAddress; }
            // Never call InterruptEvent.Wait from idle or an IRQ-off path.
            SchedulerThread? caller = SchedulerManager.CurrentCpuState?.CurrentThread;
            if (!SchedulerManager.IsRunning || caller == null || caller.IsIdle || !InternalCpu.InterruptsEnabled)
            {
                return CabiNumbers.StatusBusy;
            }
            Serial.WriteString("[CABI WAIT] parent=" + parent.Id + " handle=" + request[2] +
                (child.IsComplete ? " already complete\n" : " pending completion\n"));
            long status = child.Wait(out ulong childPid, out int exitCode);
            if (status != CabiNumbers.StatusOk)
            {
                // Return defined ABI failures unchanged; private loader
                // diagnostics are logged, not exposed as ABI status codes.
                Serial.WriteString("[CABI WAIT] child failure parent=" + parent.Id + " status=" + status + "\n");
                return status <= CabiNumbers.StatusInvalidArgument && status >= CabiNumbers.StatusEndOfStream
                    ? status : CabiNumbers.StatusIoError;
            }
            if (childPid == 0 || childPid == parent.Id)
            {
                Serial.WriteString("[CABI WAIT] invalid completion identity parent=" + parent.Id + " child=" + childPid + "\n");
                return CabiNumbers.StatusIoError;
            }
            if (parent.Stopping || parent.StopRequested) { return CabiNumbers.StatusCancelled; }
            Span<byte> result = stackalloc byte[16];
            result.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(result, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(result.Slice(4), 1);
            BinaryPrimitives.WriteInt32LittleEndian(result.Slice(8), exitCode);
            return CopyCabiBuffer(request[4], result, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        return CabiNumbers.StatusNotSupported;
    }

    // This worker owns the child image independently of the parent. Report
    // completion after PrepareCabiImageCore has retired its account. Always
    // release the waiter on managed failure; no arbitrary child is admitted.
    private static void RunCabiChild(ulong parentId, ApplicationChild child, Func<byte[]?>? readSystemChild)
    {
        long status = CabiNumbers.StatusIoError;
        ulong childPid = 0;
        int exitCode = 0;
        bool parentBlocked;
        try
        {
            if (child.AwaitAdmission())
            {
                if (readSystemChild == null)
                {
                    status = PrepareCabiImageCore(BuildCabiChild(), "cabi-hardware-fixture.elf"u8.ToArray(),
                        out _, out _, out _, out _, out childPid, out exitCode);
                }
                else
                {
                    // Read only after admission, in ordinary kernel worker
                    // context. Never hold a parent address-space reference.
                    byte[]? supplied = null;
                    status = CabiNumbers.StatusOk;
                    try { supplied = readSystemChild(); }
                    catch (FileNotFoundException) { status = CabiNumbers.StatusNotFound; }
                    catch (InvalidDataException) { status = CabiNumbers.StatusInvalidExecutable; }
                    catch (InvalidOperationException) { status = CabiNumbers.StatusBusy; }
                    if (supplied == null)
                    {
                        if (status == CabiNumbers.StatusOk) { status = CabiNumbers.StatusIoError; }
                    }
                    else if (supplied.Length != 0x3000)
                    {
                        status = CabiNumbers.StatusInvalidExecutable;
                    }
                    else
                    {
                        // Compare and load the same private snapshot. The
                        // reference is solely an admission check, not a
                        // source of executable bytes or a fallback.
                        byte[] snapshot = (byte[])supplied.Clone();
                        byte[] approved = BuildCabiChild();
                        // The installed 0.2.17 fixture contains three data
                        // bytes. The older embedded child has zero data.
                        approved[0x2000] = 0x43;
                        approved[0x2001] = 0x41;
                        approved[0x2002] = 0x42;
                        if (!snapshot.AsSpan().SequenceEqual(approved))
                        {
                            status = CabiNumbers.StatusInvalidExecutable;
                        }
                        else
                        {
                            Serial.WriteString("[CABI CHILD] approved disk snapshot bytes=" + snapshot.Length + "\n");
                            status = PrepareCabiImageCore(snapshot, "System:/Command/CabiChild.elf"u8.ToArray(),
                                out _, out _, out _, out _, out childPid, out exitCode);
                        }
                    }
                }
            }
            else
            {
                status = CabiNumbers.StatusCancelled;
            }
        }
        catch (OutOfMemoryException) { status = CabiNumbers.StatusOutOfMemory; }
        catch (Exception ex)
        {
            status = CabiNumbers.StatusIoError;
            Serial.WriteString("[CABI CHILD] worker exception: " + ex.Message + "\n");
        }
        finally
        {
            parentBlocked = child.Complete(status, childPid, exitCode);
        }
        Serial.WriteString("[CABI CHILD] parent=" + parentId + " child=" + childPid +
            " status=" + status + " exit=" + exitCode +
            " parentBlocked=" + (parentBlocked ? "yes" : "not-observed") +
            " source=" + (readSystemChild == null ? "embedded" : "System:/Command/CabiChild.elf") + "\n");
    }

    private static byte[] BuildCabiChild()
    {
        byte[] file = new byte[0x3000];
        file[0] = 0x7f; file[1] = 69; file[2] = 76; file[3] = 70;
        file[4] = 2; file[5] = 1; file[6] = 1;
        void U16(int i, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(i, 2), value);
        void U32(int i, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(i, 4), value);
        void U64(int i, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(i, 8), value);
        void Ph(int i, uint type, uint flags, ulong offset, ulong address, ulong size, ulong memory, ulong alignment)
        {
            int at = 64 + i * 56;
            U32(at, type); U32(at + 4, flags); U64(at + 8, offset); U64(at + 16, address);
            U64(at + 32, size); U64(at + 40, memory); U64(at + 48, alignment);
        }
        U16(16, 2); U16(18, 62); U32(20, 1); U64(24, CabiHardwareBase); U64(32, 64);
        U16(52, 64); U16(54, 56); U16(56, 4);
        Ph(0, 1, 5, 0x1000, CabiHardwareBase, 58, 4096, 4096);
        Ph(1, 1, 6, 0x2000, CabiHardwareBase + 0x2000, 3, 8192, 4096);
        Ph(2, 4, 4, 0x300, 0, 52, 52, 4);
        Ph(3, 0x6474e551, 6, 0, 0, 0, 0, 16);
        U32(0x300, 14); U32(0x304, 24); U32(0x308, 1);
        "Cosmospolitan"u8.CopyTo(file.AsSpan(0x30c));
        U32(0x31c, 24); U16(0x320, 1); U64(0x324, 1);
        ReadOnlySpan<byte> program = new byte[]
        {
            0x49, 0x89, 0xfc, 0xb8, 0x01, 0x01, 0x00, 0x00, 0x48, 0x8d, 0x7c, 0x24,
            0xf8, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x24, 0x48, 0x83, 0x7c, 0x24,
            0xf8, 0x00, 0x74, 0x1c, 0xb8, 0x01, 0x01, 0x00, 0x00, 0x4c, 0x89, 0xe7,
            0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x75, 0x0c, 0xb8, 0x00, 0x01, 0x00,
            0x00, 0xbf, 0x2a, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b,
        };
        program.CopyTo(file.AsSpan(0x1000));
        return file;
    }
}
#endif
