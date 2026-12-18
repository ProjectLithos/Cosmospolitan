// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>Invocation boundary supplied by the eventual application execution engine.</summary>
internal interface IRuntimeApplicationInvoker
{
    long InvokeInitializer(in RuntimeInitializer initializer);
    int RunApplication();
}

/// <summary>
/// Concrete static-root module host for the shared startup policy. This wires bounded MethodTable
/// metadata, the actual application heap and static binding together, rather than invoking dummy
/// Bind callbacks. The execution engine still owns TypeManager, thread setup, invocation and teardown.
/// All pointers refer to stable, writable, disjoint caller-owned storage. No concurrent mutation or
/// collection during Bind/Unbind; callbacks may collect at an externally established safe point.
/// </summary>
internal static unsafe class RuntimeStaticModuleStartup
{
    internal static int Run<TInvoker>(in RuntimeModuleRegistry registry, ref RuntimeInitializerPlan plan,
        bool relative, ApplicationObjectHeap* heap, RuntimeStaticRootTable* roots,
        RuntimeStaticBinding* bindings, int bindingCapacity, RuntimeStaticBindingRecord* records,
        int recordsPerModule, ref TInvoker invoker, out RuntimeModuleFailure failure)
        where TInvoker : struct, IRuntimeApplicationInvoker
    {
        failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Bind, -1, -1, -1);
        if (!registry.IsInitialized || !plan.MatchesMode(relative) || heap == null || roots == null ||
            !roots->Matches(in registry) || bindings == null || bindingCapacity < registry.Count || recordsPerModule < 0 ||
            (long)recordsPerModule * registry.Count > int.MaxValue ||
            !RuntimeAddressRange.TryElementBytes(bindingCapacity, (uint)sizeof(RuntimeStaticBinding), out nuint bindingBytes) ||
            !RuntimeAddressRange.TryElementBytes(recordsPerModule * registry.Count, (uint)sizeof(RuntimeStaticBindingRecord), out nuint recordBytes) ||
            !ValidStorage((nuint)bindings, bindingBytes, heap, roots, in plan) ||
            !ValidStorage((nuint)records, recordBytes, heap, roots, in plan) ||
            RuntimeAddressRange.Overlaps((nuint)bindings, bindingBytes, (nuint)records, recordBytes))
        {
            return RuntimeLifecycle.StartupFailed;
        }
        // The host initializes the binding slots to default. Never overwrite a live binding.
        for (int i = 0; i < registry.Count; i++)
        {
            if (bindings[i].IsActive)
            {
                return RuntimeLifecycle.StartupFailed;
            }
        }
        Host<TInvoker> host = new()
        {
            Registry = registry,
            Heap = heap,
            Roots = roots,
            Bindings = bindings,
            Records = records,
            RecordsPerModule = recordsPerModule,
            Relative = relative,
            Invoker = invoker,
            FailedUnbind = -1
        };
        int result;
        try
        {
            result = RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure);
        }
        finally
        {
            invoker = host.Invoker;
        }
        if (host.FailedUnbind >= 0)
        {
            failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Unbind, host.FailedUnbind, -1, -1);
            return RuntimeLifecycle.StartupFailed;
        }
        return result;
    }

    private static bool ValidStorage(nuint address, nuint bytes, ApplicationObjectHeap* heap,
        RuntimeStaticRootTable* roots, in RuntimeInitializerPlan plan) =>
        bytes == 0 || ((address & 7) == 0 && RuntimeAddressRange.IsValid(address, bytes) &&
        !heap->OverlapsStorage(address, bytes) && !roots->OverlapsStorage(address, bytes) &&
        !plan.OverlapsStorage(address, bytes) &&
        !RuntimeAddressRange.Overlaps(address, bytes, (nuint)heap, (nuint)sizeof(ApplicationObjectHeap)) &&
        !RuntimeAddressRange.Overlaps(address, bytes, (nuint)roots, (nuint)sizeof(RuntimeStaticRootTable)));

    private struct Host<TInvoker> : IRuntimeModuleHost where TInvoker : struct, IRuntimeApplicationInvoker
    {
        public RuntimeModuleRegistry Registry;
        public ApplicationObjectHeap* Heap;
        public RuntimeStaticRootTable* Roots;
        public RuntimeStaticBinding* Bindings;
        public RuntimeStaticBindingRecord* Records;
        public int RecordsPerModule;
        public bool Relative;
        public TInvoker Invoker;
        public int FailedUnbind;

        public long BindModule(int moduleIndex, nuint header)
        {
            if (!Registry.TryGetHeader(moduleIndex, out nuint expected) || expected != header)
            {
                return -1;
            }
            RuntimeImageMap image = Registry.Image;
            RuntimeMetadataTypeProvider provider = new(in image);
            return Bindings[moduleIndex].TryBind(in Registry, moduleIndex, Relative,
                ref *Heap, ref *Roots, ref provider, Records + moduleIndex * RecordsPerModule, RecordsPerModule) ? 0 : -1;
        }

        public long InvokeInitializer(in RuntimeInitializer initializer) => Invoker.InvokeInitializer(in initializer);

        public int RunApplication() => Invoker.RunApplication();

        public void UnbindModule(int moduleIndex)
        {
            if (!Bindings[moduleIndex].TryUnbind(in Registry, ref *Roots))
            {
                FailedUnbind = moduleIndex;
            }
        }
    }
}
