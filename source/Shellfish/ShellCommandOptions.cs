using System;

namespace Octopus.Shellfish;

public enum ShellCommandOptions
{
    /// <summary>
    /// Default value, equivalent to not specifying any options.
    /// </summary>
    None = 0,
    
    /// <summary>
    /// By default, if the CancellationToken is cancelled, an OperationCanceledException will be thrown, like the vast majority
    /// of other .NET code. With this option, Execute and ExecuteAsync instead return normally after cancellation.
    /// The exit code will be that of the killed process, or -1 if the process has not exited (for example with
    /// <see cref="CancellationMode.LeaveProcessRunning"/>).
    /// What happens to the process itself is controlled by <see cref="CancellationMode"/>.
    /// </summary>
    DoNotThrowOnCancellation = 0x1,
}