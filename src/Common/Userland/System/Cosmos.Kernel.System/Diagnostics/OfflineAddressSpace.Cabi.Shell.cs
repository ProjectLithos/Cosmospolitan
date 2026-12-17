// BSD-3-Clause. Inactive Shell launch preparation; never enters user mode.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    private long CheckStagedShell(ProcessRecord process, byte[] startup, ulong[] plan)
    {
        const ulong required = CabiNumbers.FeatureBootstrap | CabiNumbers.FeatureConsoleWrite |
            CabiNumbers.FeatureConsoleStyle | CabiNumbers.FeatureProcessSpawnWait | CabiNumbers.FeatureConsoleRead;
        ApplicationLaunchContext? app = process.Application;
        if (app == null || app.RequiredFeatures != required || plan[6] != required ||
            app.Registers[16] != plan[0] || app.Registers[5] != plan[2] || app.Registers[7] != plan[1] ||
            !app.Handles.CanRead(2) || !app.Handles.CanWrite(1) ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(32, 8)) != 2 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(40, 8)) != 1 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(48, 8)) != 1 ||
            Walk(plan[0], out var access) == null || access != Code)
        {
            return CabiNumbers.StatusIoError;
        }
        // Copy the actual mapped record, not just the native scratch buffer.
        byte[] observed = new byte[CabiPageBytes];
        if (!CopyCabiBuffer(plan[2], observed, false) || !observed.AsSpan().SequenceEqual(startup))
        {
            return CabiNumbers.StatusIoError;
        }
        // No live features advertised or native entry attempted. The caller
        // retires this account via StopProcess exactly as for other staged images.
        return CabiNumbers.StatusOk;
    }
}
#endif
