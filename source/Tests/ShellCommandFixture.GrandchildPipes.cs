using System;
using System.Collections.Concurrent;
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

namespace Tests;

// Mirrors the Tentacle SilentProcessRunner tests for the
// "grandchild inherits redirected pipes and outlives the immediate child" hang.
//
// Scenario in both tests:
//   1. Shellfish launches a child with redirected stdout/stderr.
//   2. The child spawns a grandchild that inherits the redirected pipe write-ends.
//   3. The child exits, leaving the grandchild orphaned and still holding the pipes.
//   4. We cancel the CancellationToken.
//   5. We expect Execute() to return promptly — kill the tree, release the pipes,
//      and propagate OperationCanceledException.
//
// If the underlying Process.WaitForExit() drains the async readers without honouring
// the token, the call hangs forever because the readers never see EOF. The test
// guards against an actual infinite hang by running Execute on a Task with a deadline,
// so we report a failure rather than blocking the runner.
public class ShellCommandFixture_GrandchildPipes
{
    static readonly TimeSpan HangGuardTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan GrandchildSpawnTimeout = TimeSpan.FromSeconds(30);

    [NixFact]
    public void Execute_WhenUnixGrandchildHoldsRedirectedPipes_ShouldNotHangAfterCancellation()
    {
        var grandchildPidFile = Path.Combine(Path.GetTempPath(), $"shellfish-grandchild-{Guid.NewGuid():N}.pid");

        // sh -c "sleep 600 & echo $! > pidfile; exit 0"
        // sh backgrounds sleep (which inherits sh's redirected stdout), writes the PID, exits.
        // sleep is reparented to init/launchd and keeps the pipe open.
        var script = $"sleep 600 & echo $! > '{grandchildPidFile}'; exit 0";

        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();
        Process? child = null;

        var executor = new ShellCommand("/bin/sh")
            .WithArguments(new[] { "-c", script })
            .CaptureProcess(p => child = p)
            .WithStdOutTarget(stdOut)
            .WithStdErrTarget(stdErr);

        try
        {
            using var cts = new CancellationTokenSource();
            var executeTask = Task.Run(() =>
            {
                try { executor.Execute(cts.Token); }
                catch (OperationCanceledException) { /* expected */ }
            });

            WaitForGrandchildSpawn(grandchildPidFile, GrandchildSpawnTimeout);
            WaitForImmediateChildExit(child!.Id);

            var sw = Stopwatch.StartNew();
            cts.Cancel();

            var completed = executeTask.Wait(HangGuardTimeout);
            sw.Stop();

            completed.Should().BeTrue(
                $"Execute() should return shortly after cancellation even when a Unix grandchild (reparented to init/launchd) " +
                $"holds the redirected pipes. Elapsed since cancel: {sw.Elapsed.TotalSeconds:F1}s");
        }
        finally
        {
            TryKillGrandchild(grandchildPidFile);
        }
    }
    
    [NixFact]
    public void Execute_WhenUnixGrandchildHoldsRedirectedPipes_ShouldNotHangAfterCancellation_Async()
    {
        var grandchildPidFile = Path.Combine(Path.GetTempPath(), $"shellfish-grandchild-{Guid.NewGuid():N}.pid");

        // sh -c "sleep 600 & echo $! > pidfile; exit 0"
        // sh backgrounds sleep (which inherits sh's redirected stdout), writes the PID, exits.
        // sleep is reparented to init/launchd and keeps the pipe open.
        var script = $"sleep 600 & echo $! > '{grandchildPidFile}'; exit 0";

        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();
        Process? child = null;

        var executor = new ShellCommand("/bin/sh")
            .WithArguments(new[] { "-c", script })
            .CaptureProcess(p => child = p)
            .WithStdOutTarget(stdOut)
            .WithStdErrTarget(stdErr);

        try
        {
            using var cts = new CancellationTokenSource();
            var executeTask = Task.Run(() =>
            {
                try { executor.ExecuteAsync(cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { /* expected */ }
            });

            WaitForGrandchildSpawn(grandchildPidFile, GrandchildSpawnTimeout);
            WaitForImmediateChildExit(child!.Id);

            var sw = Stopwatch.StartNew();
            cts.Cancel();

            var completed = executeTask.Wait(HangGuardTimeout);
            sw.Stop();

            completed.Should().BeTrue(
                $"Execute() should return shortly after cancellation even when a Unix grandchild (reparented to init/launchd) " +
                $"holds the redirected pipes. Elapsed since cancel: {sw.Elapsed.TotalSeconds:F1}s");
        }
        finally
        {
            TryKillGrandchild(grandchildPidFile);
        }
    }

    [WindowsFact]
    public void Execute_WhenWindowsGrandchildHoldsRedirectedPipes_ShouldNotHangAfterCancellation()
    {
        // Chain: PowerShell (immediate child) -> cmd.exe -> ping.exe (grandchild).
        //   1. PowerShell spawns cmd via System.Diagnostics.Process.
        //      Setting RedirectStandardInput is what flips bInheritHandles=true in .NET's
        //      Process.Start, so cmd inherits PowerShell's stdout/stderr — themselves our
        //      redirected pipes.
        //   2. cmd runs `start /b ping ...`, spawning ping with inherited handles, then
        //      exits. cmd exiting before we cancel breaks the PPID chain so Kill(true) can't
        //      find ping by tree-walk.
        //   3. PowerShell finds ping's PID via WMI (for cleanup) and waits to be killed by
        //      cancellation.
        var grandchildPidFile = Path.Combine(Path.GetTempPath(), $"shellfish-grandchild-{Guid.NewGuid():N}.pid");

        var psScript = @"
$pidFile = 'PIDFILE_PLACEHOLDER'
$pingPath = Join-Path $env:WINDIR 'System32\PING.EXE'
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = Join-Path $env:WINDIR 'System32\cmd.exe'
$psi.Arguments = '/c start /b """" ""' + $pingPath + '"" -n 60000 127.0.0.1'
$psi.UseShellExecute = $false
$psi.CreateNoWindow  = $true
# Redirecting any stream flips bInheritHandles=true in .NET's Process.Start.
$psi.RedirectStandardInput = $true
$cmd = [System.Diagnostics.Process]::Start($psi)
$cmd.StandardInput.Close()
$cmdPid = $cmd.Id
# Wait for cmd to exit — breaks the PPID chain so Kill(true) misses ping.
$cmd.WaitForExit()
# Poll until ping appears in WMI; there's a lag between cmd exiting and the
# orphaned ping becoming visible.
$deadline = (Get-Date).AddSeconds(10)
while ((Get-Date) -lt $deadline) {
    $p = Get-CimInstance Win32_Process -Filter ""ParentProcessId=$cmdPid AND Name='PING.EXE'"" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($p) { Set-Content -Path $pidFile -Value $p.ProcessId; break }
    Start-Sleep -Milliseconds 100
}
# Park PowerShell so it's still alive when we cancel — we want the cancel path
# (kill + return) to exercise the hang, not a clean exit.
Start-Sleep -Seconds 600
";
        psScript = psScript.Replace("PIDFILE_PLACEHOLDER", grandchildPidFile);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));

        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();

        var executor = new ShellCommand("powershell.exe")
            .WithArguments(new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded })
            .WithStdOutTarget(stdOut)
            .WithStdErrTarget(stdErr);

        try
        {
            using var cts = new CancellationTokenSource();
            var executeTask = Task.Run(() =>
            {
                try { executor.Execute(cts.Token); }
                catch (OperationCanceledException) { /* expected */ }
            });

            WaitForGrandchildSpawn(grandchildPidFile, GrandchildSpawnTimeout);

            var sw = Stopwatch.StartNew();
            cts.Cancel();

            var completed = executeTask.Wait(HangGuardTimeout);
            sw.Stop();

            completed.Should().BeTrue(
                $"Execute() should return shortly after cancellation even when a Windows grandchild " +
                $"holds the redirected pipes. Elapsed since cancel: {sw.Elapsed.TotalSeconds:F1}s");
        }
        finally
        {
            TryKillGrandchild(grandchildPidFile);
        }
    }

    // The direct Windows equivalent of the Unix tests above: the immediate child (cmd.exe) has already exited
    // when we cancel, and its child (ping.exe) is still holding the inherited redirected pipes.
    //   cmd /c start /b ping -n 600 127.0.0.1
    // `start /b` creates ping with bInheritHandles=TRUE and cmd's std handles (our redirected pipes), then cmd exits.
    // Unlike the PowerShell test above, nothing in the tree is alive when we cancel except the orphaned ping, so this
    // exercises the "process has exited, waiting for the streams to reach EOF" wait.
    [WindowsFact]
    public void Execute_WhenWindowsChildHasExitedAndGrandchildHoldsRedirectedPipes_ShouldNotHangAfterCancellation()
        => RunWindowsChildExitedScenario((executor, token) => executor.Execute(token));

    [WindowsFact]
    public void Execute_WhenWindowsChildHasExitedAndGrandchildHoldsRedirectedPipes_ShouldNotHangAfterCancellation_Async()
        => RunWindowsChildExitedScenario((executor, token) => executor.ExecuteAsync(token).GetAwaiter().GetResult());

    static void RunWindowsChildExitedScenario(Action<ShellCommand, CancellationToken> execute)
    {
        var stdOutLines = new ConcurrentQueue<string>();
        var stdErr = new StringBuilder();
        var childPid = 0;
        var grandchildPid = 0;

        var cmdPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var executor = new ShellCommand(cmdPath)
            // String arguments (not an argument list) so cmd sees exactly what we write here.
            .WithArguments("/c start /b ping -n 600 127.0.0.1")
            .CaptureProcess(p => Volatile.Write(ref childPid, p.Id))
            .WithStdOutTarget(line => stdOutLines.Enqueue(line))
            .WithStdErrTarget(stdErr);

        try
        {
            using var cts = new CancellationTokenSource();
            var executeTask = Task.Run(() =>
            {
                try { execute(executor, cts.Token); }
                catch (OperationCanceledException) { /* expected */ }
            });

            var deadline = DateTime.UtcNow + GrandchildSpawnTimeout;
            while (Volatile.Read(ref childPid) == 0 && DateTime.UtcNow < deadline) Thread.Sleep(10);
            childPid.Should().NotBe(0, "test setup: CaptureProcess should have given us cmd's PID");

            // Find ping by parent PID (only used for cleanup). Windows keeps the original parent PID on a process even after
            // the parent has exited, so this works whether or not cmd is still running.
            while (grandchildPid == 0 && DateTime.UtcNow < deadline)
            {
                grandchildPid = FindChildProcessId(childPid, "PING.EXE");
                if (grandchildPid == 0) Thread.Sleep(50);
            }
            grandchildPid.Should().NotBe(0, "test setup: ping.exe should have been started by cmd.exe");

            WaitForImmediateChildExit(childPid);

            // Prove ping really did inherit our redirected stdout: output must keep arriving on our pipe after cmd has gone.
            // If it doesn't, the grandchild-pipe scenario is not being exercised.
            var linesWhenChildExited = stdOutLines.Count;
            while (stdOutLines.Count <= linesWhenChildExited && DateTime.UtcNow < deadline) Thread.Sleep(50);
            stdOutLines.Count.Should().BeGreaterThan(linesWhenChildExited,
                "test setup: ping.exe should still be writing to our redirected stdout after cmd.exe has exited");
            executeTask.IsCompleted.Should().BeFalse("test setup: Execute should still be waiting for the pipes to close");

            var sw = Stopwatch.StartNew();
            cts.Cancel();

            var completed = executeTask.Wait(HangGuardTimeout);
            sw.Stop();

            completed.Should().BeTrue(
                $"Execute() should return shortly after cancellation even when the immediate child has exited and a Windows " +
                $"grandchild holds the redirected pipes. Elapsed since cancel: {sw.Elapsed.TotalSeconds:F1}s");
        }
        finally
        {
            if (grandchildPid != 0)
            {
                try { Process.GetProcessById(grandchildPid).Kill(); }
                catch { /* already gone */ }
            }
        }
    }

    // Toolhelp snapshot rather than WMI so we don't need a System.Management reference on net472.
    static int FindChildProcessId(int parentPid, string exeName)
    {
        var snapshot = CreateToolhelp32Snapshot(0x00000002 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == new IntPtr(-1)) return 0;
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
            for (var ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
            {
                if (entry.th32ParentProcessID == parentPid && string.Equals(entry.szExeFile, exeName, StringComparison.OrdinalIgnoreCase))
                    return (int)entry.th32ProcessID;
            }
            return 0;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    static void WaitForGrandchildSpawn(string pidFile, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(pidFile) && int.TryParse(SafelyReadAllText(pidFile).Trim(), out var pid) && pid > 0)
                return;
            Thread.Sleep(50);
        }
        throw new TimeoutException(
            $"Test setup failed: the grandchild PID was never written to '{pidFile}'. " +
            $"The grandchild-pipe scenario is not being exercised.");
    }

    // The grandchild PID file is written before the immediate child exits. If we cancel in that window we
    // only exercise the "child still running" path, which was never broken. Wait until the child is really gone
    // (and Process has had a moment to observe that) so the cancel lands while we are draining the pipes.
    static void WaitForImmediateChildExit(int childPid)
    {
        var deadline = DateTime.UtcNow + GrandchildSpawnTimeout;
        while (DateTime.UtcNow < deadline)
        {
            bool running;
            try { Process.GetProcessById(childPid).Dispose(); running = true; }
            catch (ArgumentException) { running = false; }
            if (!running)
            {
                Thread.Sleep(500);
                return;
            }
            Thread.Sleep(50);
        }
        throw new TimeoutException("Test setup failed: the immediate child never exited.");
    }

    static string SafelyReadAllText(string path)
    {
        try { return File.ReadAllText(path); }
        catch { return string.Empty; }
    }

    static void TryKillGrandchild(string pidFile)
    {
        try
        {
            if (!File.Exists(pidFile)) return;
            var pidText = SafelyReadAllText(pidFile).Trim();
            if (!int.TryParse(pidText, out var pid)) return;

            try { Process.GetProcessById(pid).Kill(); }
            catch { /* already gone */ }
        }
        catch { /* best-effort cleanup */ }
        finally
        {
            try { if (File.Exists(pidFile)) File.Delete(pidFile); } catch { /* ignore */ }
        }
    }
}
