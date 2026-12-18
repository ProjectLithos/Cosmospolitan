// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;

namespace Internal.Runtime;

#pragma warning disable CS0649 // Populated by the linked compiler image.
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ModuleInfoRow
{
    internal ReadyToRunSectionType SectionId;
    internal int Flags;
    internal nint Start;
    internal nint End;
    internal readonly int GetLength() => (int)(End - Start);
};
#pragma warning restore CS0649

