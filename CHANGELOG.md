# Changelog

This file lists the notable changes in each version of Shellfish. Versions before 0.4 aren't listed.

## 0.4

This version contains breaking changes. Read the sections below before you upgrade.

### Breaking changes

#### Supported frameworks are now .NET 8 and .NET Framework 4.7.2

Shellfish now targets `net8.0` and `net472`, instead of `netstandard2.0` and `net10.0`.

- Apps on .NET 8 or later, and on .NET Framework 4.7.2 or later, can upgrade without changes.
- Apps on .NET Core, or on .NET 5, 6, or 7, can no longer use Shellfish. Stay on 0.3, or upgrade the app to .NET 8 or later.
- The .NET Framework build only supports Windows. If you run it on another platform, for example with Mono, cancelling with `CancellationMode.KillProcessTree` throws a `NotSupportedException`.

#### ShellExecutor has been removed

The legacy `ShellExecutor` class has been removed, along with `ShellExecutionException`. Use `ShellCommand` instead.

If you used `ShellExecutor.ExecuteCommand`, this is the closest equivalent:

```csharp
// Before
var exitCode = ShellExecutor.ExecuteCommand(executable, arguments, workingDirectory, debug, info, error, cancel: cancellationToken);

// After
var result = await new ShellCommand(executable)
    .WithArguments(arguments)
    .WithWorkingDirectory(workingDirectory)
    .WithStdOutTarget(info)
    .WithStdErrTarget(error)
    .WithOptions(ShellCommandOptions.DoNotThrowOnCancellation)
    .ExecuteAsync(cancellationToken);
var exitCode = result.ExitCode;
```

A few things that `ShellExecutor` did for you, `ShellCommand` doesn't:

- **Output encoding:** `ShellExecutor` always read output on Windows using the system's OEM code page. `ShellCommand` uses the .NET default. If you need the old behavior, pass the encoding to `WithOutputEncoding`.
- **Debug messages:** `ShellExecutor` wrote messages to the `debug` callback about the program it was starting and its exit code. `ShellCommand` doesn't. If you need them, write them yourself.
- **Throwing on cancellation:** `ShellExecutor` returned an exit code when it was cancelled. `ShellCommand` throws an `OperationCanceledException` unless you use `ShellCommandOptions.DoNotThrowOnCancellation`, as in the example above.

#### Cancelling on Linux and macOS now kills the whole process tree

Previously, cancelling a command on Linux or macOS sent `SIGTERM` to the program, and only the program. Any child processes it started kept running.

Shellfish now kills the program and all of its child processes with `SIGKILL`, the same way it already killed the process tree on Windows. This means:

- Child processes no longer keep running after you cancel. For example, if you cancel a script that started other programs, those programs are killed too.
- Programs can no longer catch the signal and clean up, for example with a `trap` handler in a bash script.
- With `ShellCommandOptions.DoNotThrowOnCancellation`, the exit code of a cancelled command is now always 137. Previously it was either 143 or -1, depending on timing.

If you want the old behavior of killing only the program, use `CancellationMode.KillProcess`. Note that it uses `SIGKILL` rather than `SIGTERM`.

On Windows, cancelling still kills the process tree, and the exit code is still -1.

### New features

- `ShellCommand.WithCancellationMode` lets you choose what happens to the program when you cancel. The options are:
  - `CancellationMode.KillProcessTree` (the default) kills the program and any child processes it started.
  - `CancellationMode.KillProcess` kills only the program.
  - `CancellationMode.LeaveProcessRunning` doesn't kill anything. With `ShellCommandOptions.DoNotThrowOnCancellation`, the exit code is -1, because the program hasn't exited.

### Fixes

- If a standard output or standard error target threw an exception, the exception could crash your whole app, because Shellfish calls targets on a background thread. Shellfish now ignores the exception and keeps passing output to the other targets.
