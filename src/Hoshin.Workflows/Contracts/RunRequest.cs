namespace Hoshin.Workflows.Contracts;

/// <summary>The Kata steps a change runs. The wire form is the camelCase name, for example <c>writeTests</c>.</summary>
public enum KataStep
{
    /// <summary>Drafts the change documents; the only step that may ask the engineer.</summary>
    Draft,

    /// <summary>Writes a task's signatures as stubs.</summary>
    Scaffold,

    /// <summary>Writes a task's tests.</summary>
    WriteTests,

    /// <summary>Makes a task's tests pass.</summary>
    Implement,

    /// <summary>Reviews the whole change.</summary>
    Review,
}

/// <summary>
/// A Kata run the host asks the Workbench to run. It is written to the entity's <c>run</c> field when a Kata step is entered, and the
/// Workbench finds it with one filtered list call. The wire form is camelCase JSON; the schema is <c>run-request.schema.json</c>.
/// </summary>
/// <param name="Key">The correlation key, lowercase: <c>entity-step-taskIndex-attempt-seq</c>. The Workbench sends it back as the <c>kata.done</c> command id.</param>
/// <param name="Step">The step to run.</param>
/// <param name="Repo">The repository the run works in: the master repository for draft and review, the product repository otherwise.</param>
/// <param name="Branch">The branch the checkout must be on when the run starts.</param>
/// <param name="Head">The commit at the tip of <paramref name="Branch"/> when the request was written; the run starts only where it matches.</param>
/// <param name="Skill">The work skill the run uses.</param>
/// <param name="Brief">This change, this task, these files. It carries no rules about what is allowed.</param>
/// <param name="DenyPaths">The repository-relative paths the step's run-spec must refuse to write.</param>
/// <param name="Interactive">Whether the run may ask the engineer a question.</param>
public sealed record RunRequest(
    string Key,
    KataStep Step,
    string Repo,
    string Branch,
    string Head,
    string Skill,
    string Brief,
    IReadOnlyList<string> DenyPaths,
    bool Interactive);

/// <summary>Wire names for <see cref="KataStep"/>.</summary>
public static class KataSteps
{
    /// <summary>The camelCase wire name of <paramref name="step"/>.</summary>
    public static string ToWire(this KataStep step)
    {
        var name = step.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>The Kata step a chart state of the same name runs, or null when the state is not a Kata step.</summary>
    public static KataStep? FromState(string state) => state switch
    {
        "draft" => KataStep.Draft,
        "scaffold" => KataStep.Scaffold,
        "writeTests" => KataStep.WriteTests,
        "implement" => KataStep.Implement,
        "review" => KataStep.Review,
        _ => null,
    };
}
