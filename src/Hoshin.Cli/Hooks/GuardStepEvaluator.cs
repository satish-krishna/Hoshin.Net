using Hoshin.Workflow.Engine;

namespace Hoshin.Cli.Hooks;

/// <summary>
/// Evaluates step-specific target-path rules during active build (<c>Implement</c>/<c>Retry</c>) and authoring
/// (<c>WriteDocument</c>/<c>Review</c>/<c>Fix</c>) steps, covering both file-edit tools and shell redirect/<c>tee</c> targets (T06 / S7).
/// </summary>
public static class GuardStepEvaluator
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    /// The spellings of a checkout's absolute path a shell command may use: as given, with forward slashes, and for a
    /// Windows drive path the Git Bash form (<c>D:\Repos\x</c> → <c>/d/Repos/x</c>). Pure, so every form is testable on any OS.
    /// </summary>
    public static IReadOnlyList<string> CheckoutPathForms(string fullRoot)
    {
        var trimmed = fullRoot.TrimEnd('\\', '/');
        var forms = new List<string> { trimmed, trimmed.Replace('\\', '/') };
        if (trimmed.Length > 2 && trimmed[1] == ':' && char.IsAsciiLetter(trimmed[0]))
        {
            forms.Add($"/{char.ToLowerInvariant(trimmed[0])}{trimmed[2..].Replace('\\', '/')}");
        }

        return forms.Distinct(StringComparer.Ordinal).ToList();
    }

    public static string? CheckBuildTargetPath(string filePath, WorkflowRepo repo, CurrentStep step)
    {
        var full = Path.GetFullPath(filePath, repo.Root);
        if (ProtectedPaths.IsProtectedDirectoryPath(full, repo.Root))
        {
            return "The change's documents in .hoshin/, .agents/, .claude-plugin/, and .git/ are not edited during a build.";
        }

        if (string.Equals(Path.GetRelativePath(repo.Root, full), Hoshin.Workflow.Workspace.MarkerConstants.FileName, PathComparison))
        {
            return $"The marker, {Hoshin.Workflow.Workspace.MarkerConstants.FileName}, is not edited during a build.";
        }

        if (ProtectedPaths.IsInsideChangeFolder(full, step.ChangeFolder ?? repo.ChangeFolder))
        {
            return "The change folder's documents (intent, spec, plan, change.jsonc) are not edited during a build.";
        }

        // A task with no test must not change tests: the verdict refuses the same thing (NoTestPolicy), so saying it at
        // the write saves the attempt. The order of a task's writes is not checked here: the verdict's Red proves the test
        // fails without the change, whatever order the files were written in (D13).
        if (step is { Kind: StepKind.Implement or StepKind.Retry, Task: not null, IsFix: false, HasTest: false }
            && WorkflowRepo.IsTestPath(Path.GetRelativePath(repo.Root, full).Replace('\\', '/'), step.TestPatterns, step.TaskTestFiles))
        {
            return "A task with no test must not change test files.";
        }

        return null;
    }

    public static string? CheckWriteTargetPath(string filePath, WorkflowRepo repo, IReadOnlyList<string> allowedFiles, string label)
    {
        var target = Path.GetFullPath(filePath, repo.Root);
        foreach (var allowed in allowedFiles)
        {
            if (string.Equals(target, Path.GetFullPath(allowed), PathComparison))
            {
                return null;
            }
        }

        var rels = string.Join(", ", allowedFiles.Select(a => Path.GetRelativePath(repo.Root, Path.GetFullPath(a)).Replace('\\', '/')));
        return $"While the {label} is written only {rels} may change.";
    }

}
