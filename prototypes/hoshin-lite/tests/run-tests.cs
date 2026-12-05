#!/usr/bin/env dotnet
// Runs the checker on every case folder beside this file (a folder holding args.txt) and compares what it prints,
// and its exit code, with expected.txt. Rewrite the expectations with: dotnet run-tests.cs --update
#:property EnableNETAnalyzers=false

using System.Diagnostics;

var here = Path.GetDirectoryName(Path.GetFullPath(AppContext.GetData("EntryPointFilePath") as string ?? "run-tests.cs"))!;
var check = Path.GetFullPath(Path.Combine(here, "..", "plugin", "scripts", "check.cs"));
var update = args.Contains("--update");
var failed = 0;
foreach (var dir in Directory.GetDirectories(here).Where(d => File.Exists(Path.Combine(d, "args.txt"))).Order())
{
    var info = new ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
    info.ArgumentList.Add(check);
    foreach (var a in File.ReadAllText(Path.Combine(dir, "args.txt")).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
    {
        info.ArgumentList.Add(a);
    }

    using var p = Process.Start(info)!;
    var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
    p.WaitForExit();
    var actual = $"exit {p.ExitCode}\n{output.Replace("\r\n", "\n")}";
    var expectedFile = Path.Combine(dir, "expected.txt");
    var name = Path.GetFileName(dir);
    if (update)
    {
        File.WriteAllText(expectedFile, actual);
        Console.WriteLine($"updated {name}");
        continue;
    }

    var expected = File.Exists(expectedFile) ? File.ReadAllText(expectedFile).Replace("\r\n", "\n") : "";
    if (expected == actual)
    {
        Console.WriteLine($"pass {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"FAIL {name}\n--- expected\n{expected}--- actual\n{actual}");
    }
}

return failed == 0 ? 0 : 1;
