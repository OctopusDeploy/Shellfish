# Shellfish

Shellfish is a small .NET library for running command-line programs and capturing their output. It wraps `System.Diagnostics.Process` in a fluent API and takes care of the parts that are easy to get wrong:

- Reading standard output and standard error line by line as the program runs, without deadlocks
- Passing arguments safely, with quoting and escaping handled for you
- Cancelling a running program, including killing any child processes it started
- Running a program as a different user on Windows

Octopus Deploy uses Shellfish to run scripts and command-line tools in its own products.

## Install

Shellfish is available on NuGet as [Octopus.Shellfish](https://www.nuget.org/packages/Octopus.Shellfish):

```
dotnet add package Octopus.Shellfish
```

It supports .NET 8 and later, and .NET Framework 4.7.2 and later.

## Run a command

Build a `ShellCommand`, then call `ExecuteAsync`. This example runs `git status` in a repository and collects its output:

```csharp
using System.Text;
using Octopus.Shellfish;

var output = new StringBuilder();

var result = await new ShellCommand("git")
    .WithArguments(["status", "--short"])
    .WithWorkingDirectory(repositoryPath)
    .WithStdOutTarget(output)
    .WithStdErrTarget(line => logger.LogWarning(line))
    .ExecuteAsync(cancellationToken);

if (result.ExitCode != 0)
{
    throw new InvalidOperationException($"git exited with code {result.ExitCode}");
}

Console.WriteLine(output.ToString());
```

There's also a synchronous `Execute` method that works the same way.

### Arguments

When you pass a list of arguments, Shellfish quotes and escapes each one, so values with spaces or special characters reach the program intact. If you need full control, pass a single string instead and Shellfish uses it exactly as written:

```csharp
new ShellCommand("cmd.exe").WithArguments("/c echo hello");
```

### Output

You can add as many standard output and standard error targets as you need. A target can be a `StringBuilder`, an `Action<string>` that's called for each line, or your own `IOutputTarget`. If a target throws an exception, Shellfish ignores it and keeps passing output to the other targets.

### Cancellation

If you cancel the `CancellationToken` while the program is running, Shellfish kills the program and any child processes it started, then throws an `OperationCanceledException`.

You can change both parts of that:

- `WithCancellationMode` controls what happens to the program. Use `CancellationMode.KillProcess` to kill only the program itself, or `CancellationMode.Abandon` to leave it running. When Shellfish abandons a program, it still closes the program's output pipes, so the program may fail the next time it writes output.
- `WithOptions(ShellCommandOptions.DoNotThrowOnCancellation)` returns a result instead of throwing. The exit code is that of the killed program, or -1 if it's still running.

## Changes and releases

See the [changelog](CHANGELOG.md) for what's changed in each version, including breaking changes and how to upgrade.

Merges to the `main` branch are released to NuGet automatically. You don't need to create a tag.

## Contributing

See [Contributing](CONTRIBUTING.md).
