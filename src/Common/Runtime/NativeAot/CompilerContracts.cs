// Shared compiler-visible contracts extracted from Cosmos.Kernel.Core/Runtime/Stdllib.cs.

namespace System
{
    namespace Runtime
    {
        internal enum InternalGCCollectionMode
        {
            Default,
            Forced,
            Optimized
        }

        internal sealed class RuntimeExportAttribute : Attribute
        {
            // The ILC reads the export name from the constructor argument metadata.
            public string EntryPoint { get; }

            public RuntimeExportAttribute(string entry)
            {
                EntryPoint = entry;
            }
        }

        internal sealed class RuntimeImportAttribute : Attribute
        {
            public string? DllName { get; }
            public string EntryPoint { get; }

            public RuntimeImportAttribute(string entry)
            {
                EntryPoint = entry;
            }

            public RuntimeImportAttribute(string dllName, string entry)
            {
                EntryPoint = entry;
                DllName = dllName;
            }
        }
    }
}

namespace System.Runtime.CompilerServices
{
    // Calls to methods or references to fields marked with this attribute may be replaced at
    // some call sites with jit intrinsic expansions.
    // Types marked with this attribute may be specially treated by the runtime/compiler.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Field, Inherited = false)]
    internal sealed class IntrinsicAttribute : Attribute
    {
    }
}
