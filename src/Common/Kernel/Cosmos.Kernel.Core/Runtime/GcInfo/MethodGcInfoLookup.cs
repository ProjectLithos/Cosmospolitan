// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// Kernel image ownership binding; parsing is shared with other runtime hosts.
using Cosmos.Kernel.Core.Bridge;

namespace Cosmos.Kernel.Core.Runtime.GcInfo;

internal static unsafe partial class MethodGcInfoLookup
{
    public static bool TryGetMethodGcInfo(nuint ip, out MethodGcInfo info) =>
        TryGetMethodGcInfo(EhFrameNative.GetStart(), EhFrameNative.GetEnd(), ip, out info);

    public static bool TryGetMethodLSDA(nuint ip, out nuint methodStart, out byte* pLSDA) =>
        TryGetMethodLSDA(EhFrameNative.GetStart(), EhFrameNative.GetEnd(), ip, out methodStart, out pLSDA);

    internal static bool TryGetMethodCFI(nuint ip, out MethodCFIInfo info) =>
        TryGetMethodCFI(EhFrameNative.GetStart(), EhFrameNative.GetEnd(), ip, out info);
}
