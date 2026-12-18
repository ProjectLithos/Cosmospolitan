// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Runtime.CompilerServices;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Runtime;

internal static class SharedExecutionTests
{
    // Force a real non-inlined throw path, then exercise allocation, boxing and
    // precise GC while an exception is still rooted by its catch frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromCallee()
    {
        throw new InvalidOperationException("shared-nativeaot");
    }

    internal static void Run()
    {
        int finallyCount = 0;
        bool caught = false;
        bool rootSurvived = false;
        try
        {
            try
            {
                ThrowFromCallee();
            }
            finally
            {
                finallyCount++;
            }
        }
        catch (InvalidOperationException ex)
        {
            object boxed = BoxValue(46);
            byte[] payload = new byte[32];
            payload[31] = 0xA5;
            global::System.GC.Collect();
            caught = finallyCount == 1 && ex.Message == "shared-nativeaot";
            rootSurvived = (int)boxed == 46 && payload[31] == 0xA5;
        }

        Assert.True(caught && rootSurvived && finallyCount == 1,
            "shared two-pass exception dispatch, boxing, allocation and precise GC");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object BoxValue(int value) => value;
}
