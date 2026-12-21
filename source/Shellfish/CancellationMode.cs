using System;

namespace Octopus.Shellfish;

/// <summary>
/// Controls what Shellfish will do in the event of the CancellationToken firing while the launched process is still running.
/// </summary>
public enum CancellationMode
{
    /// <summary>
    /// Default value; Shellfish will attempt to kill the process and any children it may have created.
    /// Killing children is best-effort, it is not always possible to track child processes
    /// </summary>
    KillProcessTree = 0,
    
    /// <summary>
    /// Shellfish will attempt to kill just the launched process. It will not search for or attempt to kill any child processes.
    /// </summary>
    KillProcess = 1,
    
    /// <summary>
    /// Shellfish abandons the process. It does not kill the process, or otherwise ask it to shut down, so the process
    /// may keep running indefinitely.
    /// </summary>
    /// <remarks>
    /// Shellfish still closes its end of any redirected standard output and standard error pipes. This can cause the
    /// process to exit with a broken pipe error the next time it tries to write anything. Shellfish also closes the
    /// process's standard input, if you redirected it.
    /// </remarks>
    Abandon = 2,
}