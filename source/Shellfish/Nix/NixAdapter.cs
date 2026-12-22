using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;

namespace Octopus.Shellfish.Nix
{
    class NixAdapter : IXPlatAdapter
    {
        public void ConfigureStartInfoForUser(ProcessStartInfo startInfo, NetworkCredential runAs, IReadOnlyDictionary<string, string>? customEnvironmentVariables)
            => throw new PlatformNotSupportedException("NetCore on Linux or Mac does not support running a process as a different user.");

#if !NET
        // We only get here when the .NET Framework build of Shellfish is running on a non-Windows platform (e.g. Mono).
        // That isn't supported; use the .NET build of Shellfish instead, which uses Process.Kill(entireProcessTree: true).
        public void KillProcessTree(Process process)
            => throw new NotSupportedException($"{nameof(CancellationMode)}.{nameof(CancellationMode.KillProcessTree)} is not supported by the .NET Framework build of Shellfish on non-Windows platforms.");
#endif
    }
}
