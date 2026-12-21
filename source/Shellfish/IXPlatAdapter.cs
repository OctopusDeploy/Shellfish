using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;

namespace Octopus.Shellfish
{
    interface IXPlatAdapter
    {
        void ConfigureStartInfoForUser(ProcessStartInfo startInfo, NetworkCredential runAs, IReadOnlyDictionary<string, string>? customEnvironmentVariables);

#if !NET
        // On .NET we use Process.Kill(entireProcessTree: true), which works on all platforms.
        // .NET Framework has no equivalent, so we need a platform-specific implementation.
        void KillProcessTree(Process process);
#endif
    }
}
