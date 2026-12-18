// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

internal enum RuntimeInitializerPhase : byte
{
    Eager,
    Module
}

internal readonly struct RuntimeInitializer
{
    public readonly int ModuleIndex;
    public readonly RuntimeInitializerPhase Phase;
    public readonly nuint Address;

    internal RuntimeInitializer(int moduleIndex, RuntimeInitializerPhase phase, nuint address)
    {
        ModuleIndex = moduleIndex;
        Phase = phase;
        Address = address;
    }
}

/// <summary>
/// One-shot bounded plan for eager constructors and module initializers. The application
/// host supplies the compiler's relative/absolute pointer mode; all targets must lie in
/// declared RX mappings before any initialization callback can execute.
/// </summary>
internal unsafe struct RuntimeInitializerPlan
{
    private RuntimeModuleRegistry _registry;
    private RuntimeInitializer* _entries;
    private int _count;
    private bool _relative;
    private bool _prepared;
    private bool _consumed;

    internal readonly int Count => _count;

    internal readonly bool MatchesMode(bool relative) => _prepared && _relative == relative;

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        _registry.OverlapsStorage(address, bytes) || RuntimeAddressRange.Overlaps(address, bytes,
            (nuint)_entries, (nuint)_count * (nuint)sizeof(RuntimeInitializer));

    internal bool TryPrepare(in RuntimeModuleRegistry registry, bool relative,
        RuntimeInitializer* entries, int capacity)
    {
        if (_prepared || !registry.IsInitialized || capacity < 0 ||
            !RuntimeAddressRange.TryElementBytes(capacity, (uint)sizeof(RuntimeInitializer), out nuint bytes) ||
            (capacity != 0 && (entries == null || ((nuint)entries & 7) != 0 ||
             registry.OverlapsStorage((nuint)entries, bytes))))
        {
            return false;
        }

        // First pass is read-only: malformed later modules cannot publish a partial plan.
        if (!Walk(in registry, relative, null, capacity, false, out int count))
        {
            return false;
        }
        if (count != 0 && !Walk(in registry, relative, entries, capacity, false, out _))
        {
            // The metadata owner must exclude mutation across both passes. Fail closed.
            return false;
        }

        _registry = registry;
        _entries = entries;
        _count = count;
        _relative = relative;
        _prepared = true;
        return true;
    }

    internal readonly bool TryGet(int index, out RuntimeInitializer initializer)
    {
        initializer = default;
        if (!_prepared || index < 0 || index >= _count)
        {
            return false;
        }
        initializer = _entries[index];
        RuntimeImageMap image = _registry.Image;
        return initializer.ModuleIndex >= 0 && initializer.ModuleIndex < _registry.Count &&
            (initializer.Phase is RuntimeInitializerPhase.Eager or RuntimeInitializerPhase.Module) &&
            image.Contains(initializer.Address, 1, RuntimeImageAccess.Read | RuntimeImageAccess.Execute);
    }

    internal bool TryBegin(in RuntimeModuleRegistry registry)
    {
        if (!_prepared || _consumed || !_registry.Matches(in registry) ||
            !Walk(in registry, _relative, _entries, _count, true, out int count) || count != _count)
        {
            return false;
        }
        _consumed = true;
        return true;
    }

    private static bool Walk(in RuntimeModuleRegistry registry, bool relative, RuntimeInitializer* entries,
        int capacity, bool verify, out int count)
    {
        count = 0;
        RuntimeImageMap image = registry.Image;
        uint width = relative ? 4u : 8u;
        for (int phase = 0; phase < 2; phase++)
        {
            int sectionId = phase == 0 ? RuntimeModuleLayout.EagerCctor : RuntimeModuleLayout.ModuleInitializerList;
            for (int moduleIndex = 0; moduleIndex < registry.Count; moduleIndex++)
            {
                if (!registry.TryGetSection(moduleIndex, sectionId, out RuntimeModuleSection section))
                {
                    continue;
                }
                if (!section.HasExtent || section.Bytes % width != 0 || (section.Address & (width - 1)) != 0)
                {
                    return false;
                }
                uint slots = section.Bytes / width;
                if (slots > (uint)(capacity - count))
                {
                    return false;
                }
                for (uint j = 0; j < slots; j++)
                {
                    nuint slot = section.Address + j * width;
                    if (!RuntimeModuleLayout.TryResolvePointer(in image, slot, relative,
                        RuntimeImageAccess.Read | RuntimeImageAccess.Execute, 1, out nuint target))
                    {
                        return false;
                    }
                    if (entries != null)
                    {
                        if (verify)
                        {
                            RuntimeInitializer entry = entries[count];
                            if (entry.ModuleIndex != moduleIndex || entry.Phase != (RuntimeInitializerPhase)phase ||
                                entry.Address != target)
                            {
                                return false;
                            }
                        }
                        else
                        {
                            entries[count] = new RuntimeInitializer(moduleIndex, (RuntimeInitializerPhase)phase, target);
                        }
                    }
                    count++;
                }
            }
        }
        return true;
    }
}

internal enum RuntimeModuleFailurePhase : byte
{
    None,
    Plan,
    Bind,
    Eager,
    Module,
    Unbind
}

internal readonly struct RuntimeModuleFailure
{
    public readonly RuntimeModuleFailurePhase Phase;
    public readonly int ModuleIndex;
    public readonly int InitializerIndex;
    public readonly long Status;

    internal RuntimeModuleFailure(RuntimeModuleFailurePhase phase, int moduleIndex, int initializerIndex, long status)
    {
        Phase = phase;
        ModuleIndex = moduleIndex;
        InitializerIndex = initializerIndex;
        Status = status;
    }
}

/// <summary>
/// Runtime-specific adapter: bind TypeManager/statics/root ownership, call compiler initializers,
/// enter the application. Bind must undo partial work on failure; Unbind must not throw.
/// </summary>
internal interface IRuntimeModuleHost
{
    long BindModule(int moduleIndex, nuint header);
    long InvokeInitializer(in RuntimeInitializer initializer);
    int RunApplication();
    void UnbindModule(int moduleIndex);
}

/// <summary>
/// Application module lifecycle policy, called after thread/collector initialization.
/// All modules are bound before any eager constructor runs; a plan is consumed once.
/// </summary>
internal static class RuntimeModuleStartup
{
    internal static int Run<THost>(in RuntimeModuleRegistry registry, ref RuntimeInitializerPlan plan,
        ref THost host, out RuntimeModuleFailure failure) where THost : struct, IRuntimeModuleHost
    {
        failure = default;
        if (!plan.TryBegin(in registry))
        {
            failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Plan, -1, -1, -1);
            return RuntimeLifecycle.StartupFailed;
        }

        int bound = 0;
        try
        {
            for (; bound < registry.Count; bound++)
            {
                if (!registry.TryGetHeader(bound, out nuint header))
                {
                    failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Bind, bound, -1, -1);
                    return RuntimeLifecycle.StartupFailed;
                }
                long status = host.BindModule(bound, header);
                if (status != 0)
                {
                    failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Bind, bound, -1, status);
                    return RuntimeLifecycle.StartupFailed;
                }
            }

            for (int i = 0; i < plan.Count; i++)
            {
                if (!plan.TryGet(i, out RuntimeInitializer initializer))
                {
                    failure = new RuntimeModuleFailure(RuntimeModuleFailurePhase.Plan, -1, i, -1);
                    return RuntimeLifecycle.StartupFailed;
                }
                long status = host.InvokeInitializer(in initializer);
                if (status != 0)
                {
                    RuntimeModuleFailurePhase phase = initializer.Phase == RuntimeInitializerPhase.Eager
                        ? RuntimeModuleFailurePhase.Eager : RuntimeModuleFailurePhase.Module;
                    failure = new RuntimeModuleFailure(phase, initializer.ModuleIndex, i, status);
                    return RuntimeLifecycle.StartupFailed;
                }
            }
            return host.RunApplication();
        }
        finally
        {
            while (bound > 0)
            {
                bound--;
                host.UnbindModule(bound);
            }
        }
    }
}
