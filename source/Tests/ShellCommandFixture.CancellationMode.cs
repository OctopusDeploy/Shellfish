using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Octopus.Shellfish;
using Tests.Plumbing;
using Xunit;

// ReSharper disable MethodHasAsyncOverload

namespace Tests;

// Each test launches a process which starts a child process of its own and then stays running, waiting for that child.
// We cancel once the child has started and check which of the two are still alive afterwards.
//   Linux/macOS: bash -> sleep
//   Windows:     powershell -> ping
public class ShellCommandFixture_CancellationMode
{
    static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(10);

    // How long we watch a process that should have been left running, to make sure it isn't on its way out
    static readonly TimeSpan StillRunningGracePeriod = TimeSpan.FromSeconds(1);

    [Theory, InlineData(SyncBehaviour.Sync), InlineData(SyncBehaviour.Async)]
    public async Task KillProcessTree_ShouldKillTheProcessAndItsChildren(SyncBehaviour behaviour)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand().WithCancellationMode(CancellationMode.KillProcessTree);

        await scenario.ExecuteAndCancel(command, behaviour, expectThrow: true);

        WaitForExit(scenario.ParentPid).Should().BeTrue("the launched process should have been killed");
        WaitForExit(scenario.ChildPid).Should().BeTrue("the child of the launched process should have been killed");
    }

    [Theory, InlineData(SyncBehaviour.Sync), InlineData(SyncBehaviour.Async)]
    public async Task DefaultCancellationMode_ShouldKillTheProcessAndItsChildren(SyncBehaviour behaviour)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand(); // no WithCancellationMode; KillProcessTree is the default

        await scenario.ExecuteAndCancel(command, behaviour, expectThrow: true);

        WaitForExit(scenario.ParentPid).Should().BeTrue("the launched process should have been killed");
        WaitForExit(scenario.ChildPid).Should().BeTrue("the child of the launched process should have been killed");
    }

    [Theory, InlineData(SyncBehaviour.Sync), InlineData(SyncBehaviour.Async)]
    public async Task KillProcess_ShouldKillOnlyTheProcess(SyncBehaviour behaviour)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand().WithCancellationMode(CancellationMode.KillProcess);

        await scenario.ExecuteAndCancel(command, behaviour, expectThrow: true);

        WaitForExit(scenario.ParentPid).Should().BeTrue("the launched process should have been killed");
        IsStillRunning(scenario.ChildPid).Should().BeTrue("the child of the launched process should have been left running");
    }

    [Theory, InlineData(SyncBehaviour.Sync), InlineData(SyncBehaviour.Async)]
    public async Task LeaveProcessRunning_ShouldNotKillAnything(SyncBehaviour behaviour)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand().WithCancellationMode(CancellationMode.LeaveProcessRunning);

        await scenario.ExecuteAndCancel(command, behaviour, expectThrow: true);

        IsStillRunning(scenario.ParentPid).Should().BeTrue("the launched process should have been left running");
        IsStillRunning(scenario.ChildPid).Should().BeTrue("the child of the launched process should have been left running");
    }

    [Theory, InlineData(SyncBehaviour.Sync), InlineData(SyncBehaviour.Async)]
    public async Task LeaveProcessRunning_DoNotThrowOnCancellation_ShouldReturnImmediatelyWithNoExitCode(SyncBehaviour behaviour)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand()
            .WithCancellationMode(CancellationMode.LeaveProcessRunning)
            .WithOptions(ShellCommandOptions.DoNotThrowOnCancellation);

        var sw = Stopwatch.StartNew();
        var result = await scenario.ExecuteAndCancel(command, behaviour, expectThrow: false);
        sw.Stop();

        result!.ExitCode.Should().Be(-1, "the process is still running, so there is no exit code");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "we should not wait for a process we have left running");
        IsStillRunning(scenario.ParentPid).Should().BeTrue("the launched process should have been left running");
    }

    [Theory, InlineData(CancellationMode.KillProcessTree), InlineData(CancellationMode.KillProcess)]
    public async Task Kill_DoNotThrowOnCancellation_ShouldReturnTheExitCodeOfTheKilledProcess(CancellationMode mode)
    {
        using var scenario = new ParentAndChildScenario();
        var command = scenario.CreateCommand()
            .WithCancellationMode(mode)
            .WithOptions(ShellCommandOptions.DoNotThrowOnCancellation);

        var result = await scenario.ExecuteAndCancel(command, SyncBehaviour.Sync, expectThrow: false);

        // Process.Kill is SIGKILL on Unix (128 + 9) and TerminateProcess(-1) on Windows
        result!.ExitCode.Should().Be(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? -1 : 137);
    }

    [Fact]
    public void WithCancellationMode_ShouldRejectUnknownValues()
    {
        var command = new ShellCommand("echo");
        command.Invoking(c => c.WithCancellationMode((CancellationMode)12345)).Should().Throw<ArgumentOutOfRangeException>();
    }

    static bool WaitForExit(int pid)
    {
        var deadline = DateTime.UtcNow + ExitTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsAlive(pid)) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    static bool IsStillRunning(int pid)
    {
        var deadline = DateTime.UtcNow + StillRunningGracePeriod;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsAlive(pid)) return false;
            Thread.Sleep(50);
        }
        return true;
    }

    static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }

        // A killed process whose parent has already gone is reparented, and stays a zombie until its new parent reaps it.
        // In a container where PID 1 doesn't reap orphans, that is forever. A zombie isn't running, so count it as dead.
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var state = stat.Substring(stat.LastIndexOf(')') + 2, 1); // "pid (comm) S ..."
                return state is not ("Z" or "X");
            }
            catch (IOException)
            {
                return false;
            }
        }

        return true;
    }

    static void TryKill(int pid)
    {
        if (pid == 0) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
        }
        catch
        {
            // already gone
        }
    }

    sealed class ParentAndChildScenario : IDisposable
    {
        readonly string childPidFile = Path.Combine(Path.GetTempPath(), $"shellfish-child-{Guid.NewGuid():N}.pid");
        int parentPid;

        public int ParentPid => Volatile.Read(ref parentPid);
        public int ChildPid { get; private set; }

        public ShellCommand CreateCommand()
        {
            ShellCommand command;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var script = $"""
                              $p = Start-Process -FilePath (Join-Path $env:WINDIR 'System32\PING.EXE') -ArgumentList '-n','600','127.0.0.1' -WindowStyle Hidden -PassThru
                              Set-Content -Path '{childPidFile}' -Value $p.Id
                              Wait-Process -Id $p.Id
                              """;
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                command = new ShellCommand("powershell.exe").WithArguments(["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded]);
            }
            else
            {
                // `wait` keeps bash running (and so the parent of sleep) until we cancel
                command = new ShellCommand("/bin/bash").WithArguments(["-c", $"sleep 600 & echo $! > '{childPidFile}'; wait"]);
            }

            return command.CaptureProcess(p => Volatile.Write(ref parentPid, p.Id));
        }

        public async Task<ShellCommandResult?> ExecuteAndCancel(ShellCommand command, SyncBehaviour behaviour, bool expectThrow)
        {
            using var cts = new CancellationTokenSource();
            var executeTask = behaviour == SyncBehaviour.Async
                ? command.ExecuteAsync(cts.Token)
                : Task.Run(() => command.Execute(cts.Token));

            ChildPid = WaitForChildPid();
            cts.Cancel();

            var completed = await Task.WhenAny(executeTask, Task.Delay(SetupTimeout));
            completed.Should().BeSameAs(executeTask, "Execute should return promptly after cancellation");

            if (expectThrow)
            {
                Func<Task> awaitExecute = () => executeTask;
                await awaitExecute.Should().ThrowAsync<OperationCanceledException>();
                return null;
            }

            return await executeTask;
        }

        int WaitForChildPid()
        {
            var deadline = DateTime.UtcNow + SetupTimeout;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (File.Exists(childPidFile) && int.TryParse(File.ReadAllText(childPidFile).Trim(), out var pid) && pid > 0)
                    {
                        ParentPid.Should().NotBe(0, "test setup: CaptureProcess should have given us the launched process' PID");
                        return pid;
                    }
                }
                catch (IOException)
                {
                    // the script is still writing the file
                }

                Thread.Sleep(50);
            }

            throw new TimeoutException($"Test setup failed: the child process' PID was never written to '{childPidFile}'.");
        }

        public void Dispose()
        {
            TryKill(ChildPid);
            TryKill(ParentPid);
            try { File.Delete(childPidFile); } catch { /* ignore */ }
        }
    }
}
