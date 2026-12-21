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
    /// Shellfish will leave the process running upon cancellation, it is up to the process to exit on its own.
    /// </summary>
    LeaveProcessRunning = 2,
}