using System.Diagnostics;
using System.Text;

namespace Poc.Steps;

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;

    public string Tail(int lines = 40)
    {
        var all = (StdOut + "\n" + StdErr).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('\n', all.TakeLast(lines));
    }
}

/// <summary>Runs a child process to completion and captures its output.</summary>
public static class Proc
{
    public static ProcResult Run(string file, IEnumerable<string> args, string cwd, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}.");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        if (!p.WaitForExit(timeout ?? TimeSpan.FromMinutes(10)))
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return new ProcResult(-1, stdout.ToString(), stderr + "\n[timed out]");
        }
        p.WaitForExit();
        return new ProcResult(p.ExitCode, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Runs a command line through the platform shell, for test commands written in a plan.</summary>
    public static ProcResult Shell(string commandLine, string cwd, TimeSpan? timeout = null) =>
        OperatingSystem.IsWindows()
            ? Run("cmd.exe", ["/d", "/s", "/c", commandLine], cwd, timeout)
            : Run("/bin/sh", ["-c", commandLine], cwd, timeout);
}
