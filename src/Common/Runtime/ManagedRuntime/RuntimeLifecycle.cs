// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
namespace Cosmospolitan.Runtime.Shared;

/// <summary>Ordered startup phases for an application-local runtime.</summary>
internal enum RuntimeStage
{
    Thread,
    Collector,
    Modules,
    Initializers
}

/// <summary>Host-specific stages. Start must undo partial work on failure; Stop must not throw.</summary>
internal interface IRuntimeStages
{
    long Start(RuntimeStage stage);
    void Stop(RuntimeStage stage);
    int RunApplication();
}

/// <summary>Common managed policy. A struct host avoids boxing and delegates during bootstrap.</summary>
internal static class RuntimeLifecycle
{
    internal const int StartupFailed = 125;

    internal static int Run<THost>(ref THost host, out long startupStatus)
        where THost : struct, IRuntimeStages
    {
        startupStatus = 0;
        int completed = 0;
        try
        {
            for (; completed < 4; completed++)
            {
                startupStatus = host.Start((RuntimeStage)completed);
                if (startupStatus != 0)
                {
                    return StartupFailed;
                }
            }
            return host.RunApplication();
        }
        finally
        {
            while (completed > 0)
            {
                completed--;
                host.Stop((RuntimeStage)completed);
            }
        }
    }
}
