// BSD-3-Clause. Fail-closed build-time approval of one independent ELF.
#if ARCH_X64
using System;
using System.Runtime.InteropServices;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_managed_digest_matches")]
    internal static unsafe partial int ManagedDigestMatches(byte* image, nuint bytes, byte* digest, nuint digestBytes);
}

internal static partial class ApprovedCabiManaged
{
    // No approval unless the trusted build generated and supplied the partial.
    static partial void Configure(ref string digest, ref ulong trapReturn);

    internal static unsafe bool Matches(byte[] image, out ulong trapReturn)
    {
        string digest = string.Empty;
        trapReturn = 0;
        Configure(ref digest, ref trapReturn);
        if (digest.Length != 64 || trapReturn == 0) { return false; }
        Span<byte> expected = stackalloc byte[32];
        for (int i = 0; i < expected.Length; i++)
        {
            int high = Hex(digest[i * 2]), low = Hex(digest[i * 2 + 1]);
            if (high < 0 || low < 0) { return false; }
            expected[i] = (byte)((high << 4) | low);
        }
        fixed (byte* file = image, hash = expected)
        {
            return RootSwitchProbe.ManagedDigestMatches(file, (nuint)image.Length, hash, (nuint)expected.Length) == 1;
        }
    }

    private static int Hex(char value) => value is >= '0' and <= '9' ? value - '0' :
        value is >= 'a' and <= 'f' ? value - 'a' + 10 : -1;
}
#endif
