namespace Hoshin.Workflow.Documents;

/// <summary>
/// How a plan task is verified. The plan declares it on every task; the engine chooses the verdict from it alone and
/// never infers it from the task's other fields (D14).
/// </summary>
public enum PlanTaskKind
{
    /// <summary>A test that fails first, then a production change that makes it pass: two commits.</summary>
    RedGreen,

    /// <summary>A change to tests only, such as fixing a test's synchronization: Green only, one <c>test</c> commit.</summary>
    TestOnly,

    /// <summary>A change with no testable behavior, such as configuration: one commit, proved by the <c>build.finish</c> checks.</summary>
    NoTest,

    /// <summary>A change to documentation only: one <c>docs</c> commit.</summary>
    Docs,
}

/// <summary>The wire names of <see cref="PlanTaskKind"/> and what each kind requires of a task.</summary>
public static class PlanTaskKinds
{
    private static readonly (PlanTaskKind Kind, string Wire)[] Names =
    [
        (PlanTaskKind.RedGreen, "red-green"),
        (PlanTaskKind.TestOnly, "test-only"),
        (PlanTaskKind.NoTest, "no-test"),
        (PlanTaskKind.Docs, "docs"),
    ];

    public static IReadOnlyList<string> WireNames { get; } = Names.Select(n => n.Wire).ToList();

    public static bool TryParse(string? wire, out PlanTaskKind kind)
    {
        foreach (var (k, w) in Names)
        {
            if (string.Equals(w, wire, StringComparison.Ordinal))
            {
                kind = k;
                return true;
            }
        }

        kind = default;
        return false;
    }

    public static string ToWire(this PlanTaskKind kind) => Names.First(n => n.Kind == kind).Wire;

    /// <summary>Whether a task of this kind has a <c>test</c> command; the others must not have one.</summary>
    public static bool HasTest(this PlanTaskKind kind) => kind is PlanTaskKind.RedGreen or PlanTaskKind.TestOnly;
}
