// BSD-3-Clause. Private handle namespace for a single suspended application owner.
using System.Threading;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>A child result shared between its service worker and one parent waiter.</summary>
internal sealed class ApplicationChild
{
    private readonly InterruptEvent _admission = new();
    private readonly InterruptEvent _finished = new();
    private int _launchDecision; // 0 pending, 1 admitted, -1 cancelled.
    private int _complete;
    private long _status;
    private int _exitCode;
    private ulong _pid;
    private SchedulerThread? _waiter;

    internal bool IsComplete => Volatile.Read(ref _complete) != 0;

    // Publication is a one-shot decision made by the parent after copying
    // the handle to its validated output. A queued worker cannot execute the
    // child before that decision and does not poll while waiting for it.
    internal void DecideLaunch(bool admitted)
    {
        Volatile.Write(ref _launchDecision, admitted ? 1 : -1);
        _admission.Signal();
    }

    internal bool AwaitAdmission()
    {
        int decision;
        while ((decision = Volatile.Read(ref _launchDecision)) == 0)
        {
            _admission.Wait();
        }
        return decision == 1;
    }

    // The child service worker is the only producer. Publish all fields
    // before signaling. Closing the parent's handle does not cancel it.
    internal bool Complete(long status, ulong pid, int exitCode)
    {
        // Diagnostic evidence only: the worker and parent run on the BSP.
        // Record an actual Blocked state, not merely a pending wait request.
        bool parentBlocked = Volatile.Read(ref _waiter)?.State == SchedulerThreadState.Blocked;
        _status = status;
        _pid = pid;
        _exitCode = exitCode;
        Volatile.Write(ref _complete, 1);
        _finished.Signal();
        return parentBlocked;
    }

    // One suspended parent owns the handle table. Check the durable result
    // first; a completion racing the wait is latched by InterruptEvent.
    // No timed checks, and no idle-thread fallback is allowed by the caller.
    internal long Wait(out ulong pid, out int exitCode)
    {
        if (!IsComplete)
        {
            Volatile.Write(ref _waiter, SchedulerManager.CurrentCpuState?.CurrentThread);
            try
            {
                while (!IsComplete)
                {
                    _finished.Wait();
                }
            }
            finally
            {
                Volatile.Write(ref _waiter, null);
            }
        }
        pid = _pid;
        exitCode = _exitCode;
        return _status;
    }
}

/// <summary>Bounded, non-reusing process-local handles. No kernel pointers escape.</summary>
internal sealed class ApplicationHandles
{
    private const int Capacity = 16;
    private readonly ulong[] _children = new ulong[Capacity];
    private readonly ApplicationChild?[] _results = new ApplicationChild?[Capacity];
    private ulong _next = 3;
    private bool _output;
    private bool _input;
    private bool _diagnostic;

    internal ApplicationHandles(bool output, bool input, bool diagnostic = false)
    {
        _output = output;
        _input = input;
        _diagnostic = diagnostic;
        if (diagnostic) { _next = 4; }
    }

    internal bool CanWrite(ulong handle) => (handle == 1 && _output) || (handle == 3 && _diagnostic);
    internal bool CanRead(ulong handle) => handle == 2 && _input;

    // Reserve before queueing any side effect. Only the parent touches the
    // slots; the worker retains the separate result object if a handle closes.
    internal bool ReserveChild(out ulong handle, out ApplicationChild? child)
    {
        handle = 0;
        child = null;
        if (_next == ulong.MaxValue) { return false; }
        for (int i = 0; i < Capacity; i++)
        {
            if (_children[i] != 0) { continue; }
            child = new ApplicationChild();
            handle = _next++;
            _results[i] = child;
            _children[i] = handle;
            return true;
        }
        return false;
    }

    internal ApplicationChild? FindResult(ulong handle)
    {
        int slot = FindChild(handle);
        return slot < 0 ? null : _results[slot];
    }

    internal bool Close(ulong handle)
    {
        if (handle == 3 && _diagnostic) { _diagnostic = false; return true; }
        if (handle == 1 && _output) { _output = false; return true; }
        if (CanRead(handle)) { _input = false; return true; }
        int slot = FindChild(handle);
        if (slot < 0) { return false; }
        _children[slot] = 0;
        _results[slot] = null;
        return true;
    }

    private int FindChild(ulong handle)
    {
        if (handle < 3) { return -1; }
        for (int i = 0; i < Capacity; i++)
        {
            if (_children[i] == handle) { return i; }
        }
        return -1;
    }
}
