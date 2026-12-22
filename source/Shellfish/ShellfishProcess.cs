using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Shellfish.Nix;
using Octopus.Shellfish.Windows;

namespace Octopus.Shellfish;

class ShellfishProcess : IDisposable
{
    static readonly IXPlatAdapter XPlatAdapter = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        ? new WindowsAdapter()
        : new NixAdapter();

    // With DoNotThrowOnCancellation we return the exit code of the killed process. Killing is asynchronous, so we
    // wait up to this long for the process to actually exit.
    static readonly TimeSpan WaitForExitAfterKill = TimeSpan.FromSeconds(5);

    readonly Process process = new();
    readonly ShellCommandOptions? commandOptions;
    readonly CancellationMode cancellationMode;
    readonly Action<Process>? onCaptureProcess;

    bool stdOutRedirected;
    bool stdErrRedirected;

    // Completed when the process itself exits (the Exited event fires).
    readonly TaskCompletionSource<bool> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Completed when the corresponding stream reaches EOF (the DataReceived event fires with null Data).
    // A stream only reaches EOF when *every* process holding the write end of the pipe has closed it, which
    // may be long after our immediate child has exited if it spawned something that inherited the handle.
    readonly TaskCompletionSource<bool> stdOutEof = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<bool> stdErrEof = new(TaskCreationOptions.RunContinuationsAsynchronously);

    InputState? inputState;

    public ShellfishProcess(
        string executable,
        ShellCommandArguments arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentVariables,
        NetworkCredential? credential,
        ShellCommandOptions? commandOptions,
        CancellationMode cancellationMode,
        Action<Process>? onCaptureProcess,
        Encoding? outputEncoding,
        IReadOnlyCollection<IOutputTarget>? stdOutTargets,
        IReadOnlyCollection<IOutputTarget>? stdErrTargets,
        IInputSource? stdInSource)
    {
        this.commandOptions = commandOptions;
        this.cancellationMode = cancellationMode;
        this.onCaptureProcess = onCaptureProcess;
        process.StartInfo.FileName = executable;

        ConfigureArguments(arguments);

        if (workingDirectory is not null) process.StartInfo.WorkingDirectory = workingDirectory;

        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;

        if (outputEncoding is not null)
        {
            process.StartInfo.StandardOutputEncoding = outputEncoding;
            process.StartInfo.StandardErrorEncoding = outputEncoding;
        }

        if (credential is not null)
        {
            XPlatAdapter.ConfigureStartInfoForUser(process.StartInfo, credential, environmentVariables);
        }
        else // exec as the current user
        {
            // Accessing the ProcessStartInfo.EnvironmentVariables dictionary will preload the environment variables for the current process
            // Then we'll add/overwrite with the customEnvironmentVariables           
            if (environmentVariables is { Count: > 0 })
            {
                foreach (var kvp in environmentVariables)
                {
                    process.StartInfo.EnvironmentVariables[kvp.Key] = kvp.Value;
                }
            }
        }

        ConfigureStdOut(stdOutTargets);
        ConfigureStdErr(stdErrTargets);
        ConfigureStdIn(stdInSource);
    }

    public void Start()
    {
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => exited.TrySetResult(true);
        process.Start();

        onCaptureProcess?.Invoke(process);

        BeginIoStreams();
    }

    public void WaitForExit(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                // We can offload all the work to process.WaitForExit(), which waits for the process to exit, and for the
                // StdErr and StdOut streams to flush.
                // Note we CANNOT pass a timeout here as otherwise the WaitForExit implementation will not wait for the streams to flush
                process.WaitForExit();
                return;
            }

            // The parameterless process.WaitForExit() cannot be cancelled. That matters most when the process exits but
            // leaves something behind which holds our redirected pipes open: it would block until that other process exits too.
            // Instead, we wait for the same things that process.WaitForExit() does, in a way that we can cancel.
            // https://github.com/OctopusDeploy/Shellfish/issues/153
            Task.WaitAll(new Task[] { exited.Task, stdOutEof.Task, stdErrEof.Task }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            OnCancelled();
            if (commandOptions != ShellCommandOptions.DoNotThrowOnCancellation) throw;
        }
    }

    public async Task WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Process.WaitForExitAsync only exists on net5+, and on .NET Framework there is no way to asynchronously wait
            // for the output streams to flush other than tracking it ourselves, so we do the same thing for all frameworks.
            await WaitAsync(Task.WhenAll(exited.Task, stdOutEof.Task, stdErrEof.Task), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            OnCancelled();
            if (commandOptions != ShellCommandOptions.DoNotThrowOnCancellation) throw;
        }
    }

    void OnCancelled()
    {
        if (stdOutRedirected) process.CancelOutputRead();
        if (stdErrRedirected) process.CancelErrorRead();

        if (cancellationMode == CancellationMode.Abandon) return;

        Kill();

        if (commandOptions == ShellCommandOptions.DoNotThrowOnCancellation)
        {
            // We are about to return an exit code rather than throw, but killing is asynchronous, so the process may not
            // have exited yet, in which case there is no exit code to read. Give it a moment. The timed overload of
            // WaitForExit does not wait for the output streams, so anything else holding our redirected pipes open
            // cannot block this.
            process.WaitForExit((int)WaitForExitAfterKill.TotalMilliseconds);
        }
    }

    void Kill()
    {
        switch (cancellationMode)
        {
            case CancellationMode.KillProcess:
                TryKillProcess();
                break;

            case CancellationMode.KillProcessTree:
                try
                {
#if NET
                    process.Kill(entireProcessTree: true);
#else
                    XPlatAdapter.KillProcessTree(process);
#endif
                }
                catch (NotSupportedException)
                {
                    // KillProcessTree isn't supported on this platform (the .NET Framework build of Shellfish on Mono).
                    // We still kill the process itself, but let the caller know their requested mode couldn't be honoured.
                    TryKillProcess();
                    throw;
                }
                catch (Exception)
                {
                    // Killing the tree failed part-way through (e.g. a child that we don't have permission to kill, or
                    // a WMI failure). Make sure we at least kill the process itself.
                    TryKillProcess();
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(cancellationMode), cancellationMode, "Unknown cancellation mode");
        }
    }

    void TryKillProcess()
    {
        try
        {
            process.Kill();
        }
        catch (Exception)
        {
            // Best effort: we may not have permission to kill it, or (on .NET Framework) it may have already exited.
        }
    }

    // Task.WaitAsync(CancellationToken) only exists on net6+
    static async Task WaitAsync(Task task, CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled && !task.IsCompleted)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                var completed = await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false);
                if (completed != task) throw new OperationCanceledException(cancellationToken);
            }
        }

        await task.ConfigureAwait(false);
    }

    public int SafelyGetExitCode()
    {
        try
        {
            // If we were cancelled, the process may still be running: we left it running on purpose, or it hasn't
            // finished dying yet. There's no exit code to give back in that case.
            return process.HasExited ? process.ExitCode : -1;
        }
        catch (InvalidOperationException)
        {
            // Only thrown when there is no process associated with this object. We match on the type and not the
            // message, because .NET Framework localizes exception messages.
            return -1;
        }
    }

     // Common code for Execute and ExecuteAsync to handle stdin and stdout streaming
    void BeginIoStreams()
    {
        if (stdOutRedirected) process.BeginOutputReadLine();
        if (stdErrRedirected) process.BeginErrorReadLine();

        inputState?.Begin(process.StandardInput);
    }

    void ConfigureArguments(ShellCommandArguments arguments)
    {
        switch (arguments)
        {
            case ShellCommandArguments.StringType s:
                process.StartInfo.Arguments = s.Value;
                break;
            case ShellCommandArguments.ArgumentListType { Values.Length: > 0 } l:
#if NET
            // Prefer ArgumentList if we're on net5.0 or greater. Our polyfill should have the same behaviour, but
            // If we stick with the CLR we will pick up optimizations and bugfixes going forward           
            foreach (var arg in l.Values) process.StartInfo.ArgumentList.Add(arg);
#else
                process.StartInfo.Arguments = PasteArguments.JoinArguments(l.Values);
#endif
                break;
            
            // Deliberately no default case here: ShellCommandArguments.NoArgumentsType and Empty list are no-ops
        }
    }

    void ConfigureStdOut(IReadOnlyCollection<IOutputTarget>? targets)
    {
        if (targets is not { Count: > 0 })
        {
            stdOutEof.TrySetResult(true); // nothing to wait for
            return;
        }

        process.StartInfo.RedirectStandardOutput = true;
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) // don't pass nulls along to the targets, it signals EOF
            {
                stdOutEof.TrySetResult(true);
                return;
            }

            WriteToTargets(targets, e.Data);
        };
        stdOutRedirected = true;
    }

    void ConfigureStdErr(IReadOnlyCollection<IOutputTarget>? targets)
    {
        if (targets is not { Count: > 0 })
        {
            stdErrEof.TrySetResult(true); // nothing to wait for
            return;
        }

        process.StartInfo.RedirectStandardError = true;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) // don't pass nulls along to the targets, it signals EOF
            {
                stdErrEof.TrySetResult(true);
                return;
            }

            WriteToTargets(targets, e.Data);
        };
        stdErrRedirected = true;
    }

    static void WriteToTargets(IReadOnlyCollection<IOutputTarget> targets, string line)
    {
        foreach (var target in targets)
        {
            try
            {
                target.WriteLine(line);
            }
            catch
            {
                // Output callbacks run on a threadpool thread inside Process's stream reader. An exception escaping from here
                // would be rethrown on the threadpool and take down the whole process, and would also stop us reading the
                // stream. There is nothing we could reasonably do with the exception, so we swallow it and carry on, so that
                // one failing target doesn't stop the others (or later lines) from being written.
            }
        }
    }

    void ConfigureStdIn(IInputSource? source)
    {
        if (source is null) return;

        process.StartInfo.RedirectStandardInput = true;
        inputState = new InputState(source);
    }

    public void Dispose()
    {
        inputState?.Dispose();
        process.Dispose();
    }

    class InputState(IInputSource source) : IDisposable
    {
        InputQueue? inputQueue;
        IDisposable? unsubscribeDisposable;

        public void Begin(StreamWriter writer)
        {
            inputQueue = new InputQueue(writer);
            unsubscribeDisposable = source.Subscribe(inputQueue);
        }

        public void Dispose()
        {
            inputQueue?.OnCompleted();
            unsubscribeDisposable?.Dispose();
        }
    }
}