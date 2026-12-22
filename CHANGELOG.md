# Changelog

This file lists the changes to Shellfish's public API in each version, newest first. Bug fixes and internal changes aren't listed for versions before 0.4.

Before 0.3, the patch number was a build number, so it isn't sequential. Each version below is the first release on NuGet that contains the change.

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
  - `CancellationMode.Abandon` doesn't kill the program or ask it to stop, so it may keep running indefinitely. Shellfish still closes the program's output pipes, so the program may fail with a broken pipe error the next time it writes output. With `ShellCommandOptions.DoNotThrowOnCancellation`, the exit code is -1, because the program hasn't exited.
- The `net8.0` build is now marked as AOT compatible, so you can use Shellfish in apps published with Native AOT or trimming.

### Fixes

- If a standard output or standard error target threw an exception, the exception could crash your whole app, because Shellfish calls targets on a background thread. Shellfish now ignores the exception and keeps passing output to the other targets.
- With `ShellCommandOptions.DoNotThrowOnCancellation`, if the program hadn't exited by the time Shellfish returned, you got an `InvalidOperationException` instead of an exit code of -1 on .NET Framework with a language other than English. Shellfish now returns -1 on every language.

## 0.3.3106

Released November 18, 2026.

### Breaking changes

- Removed the `net8.0` target. Shellfish now targets `netstandard2.0` and `net10.0`, so apps on .NET 8 and .NET 9 use the `netstandard2.0` build.

## 0.2.3062

Released October 9, 2026.

### New features

- Added a `net10.0` target, alongside `netstandard2.0` and `net8.0`.

## 0.2.2778

Released January 21, 2026.

### New features

- Added `ShellCommand.CaptureProcess`, which gives you the underlying `System.Diagnostics.Process` as soon as it starts.

## 0.2.2411

Released February 14, 2025.

### New features

- Added `ShellCommand.ToString()`, which describes the command with a placeholder in place of its arguments, so it's safe to log. `ShellCommand.ToString(bool includeArguments)` can include the real arguments.

## 0.2.2293

Released January 20, 2025.

### Breaking changes

- When you cancel `ShellCommand.Execute` or `ShellCommand.ExecuteAsync`, they now throw an `OperationCanceledException`. Previously, they returned a result.

### New features

- Added `ShellCommand.WithOptions` and `ShellCommandOptions`. Use `ShellCommandOptions.DoNotThrowOnCancellation` to return a result when you cancel, as before.

## 0.2.2130

Released November 28, 2024.

### Breaking changes

- Removed `IInputSource`, `IInputSourceObserver`, `InputQueue`, and `ShellCommand.WithStdInSource(IInputSource)` from the public API while the design of standard input support settles. `WithStdInSource(string)` is still available.

## 0.2.2118

Released November 27, 2024.

### New features

- Added standard input support. `WithStdInSource(string)` writes a line to the program's standard input.
- Added `IInputSource`, `IInputSourceObserver`, `InputQueue`, and `ShellCommand.WithStdInSource(IInputSource)` for custom input sources.

## 0.2.2076

Released November 20, 2024.

### New features

- Added `ShellCommand`, a fluent API for running programs. It has `WithArguments`, `WithWorkingDirectory`, `WithEnvironmentVariables`, `WithCredentials`, `WithOutputEncoding`, `WithStdOutTarget`, `WithStdErrTarget`, `Execute`, and `ExecuteAsync`.
- Added `IOutputTarget`, plus extension methods to use a `StringBuilder` or an `Action<string>` as an output target.
- Added `ShellCommandResult`, which holds the exit code.
- Added a `net8.0` target, alongside `netstandard2.0`.

### Changes

- Updated dependencies to System.Management 8.0.0, System.DirectoryServices.AccountManagement 8.0.1, and System.Security.AccessControl 6.0.1.

## 0.2.748

Released July 13, 2022.

### Breaking changes

- Removed the `net462`, `netcoreapp3.1`, and `net5.0` targets. Shellfish now only targets `netstandard2.0`.

### Changes

- Updated dependencies to System.Management 6.0.0, System.DirectoryServices.AccountManagement 6.0.0, System.Security.AccessControl 6.0.0, and Microsoft.Win32.Registry 5.0.0.

## 0.2.606

Released April 14, 2022.

### Breaking changes

- Raised the .NET Framework target from `net452` to `net462`.

## 0.2.582

Released February 24, 2022.

This is the first public release. It contains:

- `ShellExecutor.ExecuteCommand`, which runs a program and waits for it to exit, and `ShellExecutor.ExecuteCommandWithoutWaiting`
- `ShellExecutionException`
- Targets for `net452`, `netstandard2.0`, `netcoreapp3.1`, and `net5.0`
