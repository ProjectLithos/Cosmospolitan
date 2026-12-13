/*
 * Cosmospolitan .NET 10 bare-metal System.Native compatibility export.
 *
 * .NET's Unix System.Private.CoreLib may generate a call to
 * SystemNative_SysLog(SysLogPriority, const char *, const char *).
 * Bare-metal Cosmospolitan has no Unix syslog daemon or libc syslog().
 *
 * TEMPORARY LIMITATION: messages supplied here are dropped. Once the kernel
 * has a reliable early serial logging interface, replace this implementation
 * with the kernel logger and include safe formatting of arg1. Do not call
 * libc syslog(), which has no OS implementation in this environment.
 *
 * Keep the ABI synchronized with dotnet/runtime release/10.0
 * src/native/libs/System.Native/pal_process.h.
 */

void SystemNative_SysLog(int priority, const char *message, const char *arg1)
{
    (void)priority;
    (void)message;
    (void)arg1;
}
