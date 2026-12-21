using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
#if !NET
using System.Management;
#endif
using System.Net;
using System.Runtime.Versioning;

namespace Octopus.Shellfish.Windows
{
    [SupportedOSPlatform("Windows")]
    class WindowsAdapter : IXPlatAdapter
    {
        public void ConfigureStartInfoForUser(ProcessStartInfo startInfo, NetworkCredential runAs, IReadOnlyDictionary<string, string>? customEnvironmentVariables)
        {
#pragma warning disable PC001 // API not supported on all platforms
#pragma warning disable CA1416 // This call site is reachable on all platforms.
            startInfo.UserName = runAs.UserName;
            startInfo.Domain = runAs.Domain;
            startInfo.Password = runAs.SecurePassword;
            startInfo.LoadUserProfile = true;
#pragma warning restore CA1416
#pragma warning restore PC001 // API not supported on all platforms

            WindowStationAndDesktopAccess.GrantAccessToWindowStationAndDesktop(runAs.UserName, runAs.Domain);

            if (customEnvironmentVariables != null && customEnvironmentVariables.Any())
                WindowsEnvironmentVariableHelper.SetEnvironmentVariablesForTargetUser(startInfo, runAs, customEnvironmentVariables);
        }

#if !NET
        public void KillProcessTree(Process process)
            => KillProcessTree(process.Id);

        // Kills the children (found via WMI by parent process ID) depth-first, then the process itself.
        static void KillProcessTree(int pid)
        {
            using (var searcher = new ManagementObjectSearcher("Select * From Win32_Process Where ParentProcessID=" + pid))
            {
                using (var moc = searcher.Get())
                {
                    foreach (var mo in moc.OfType<ManagementObject>())
                        KillProcessTree(Convert.ToInt32(mo["ProcessID"]));
                }
            }

            try
            {
                using var proc = Process.GetProcessById(pid);
                proc.Kill();
            }
            catch (ArgumentException)
            {
                // The process already exited.
            }
        }
#endif
    }
}