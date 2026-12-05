using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// The task kinds the statechart light track can build. Kept apart from <see cref="LightTrackBounds"/>, which the commit path of today's fix also uses:
/// that path still builds every kind, so this refusal must not reach it.
/// </summary>
public static class LightTrackKinds
{
    /// <summary>One problem per task whose kind is not <c>red-green</c>, naming the task and its kind; empty when every task builds.</summary>
    public static List<Problem> Check(PlanReadResult read, string planFile)
    {
        ArgumentNullException.ThrowIfNull(read);
        return
        [
            .. read.Document.Tasks
                .Where(t => t.Kind is { } kind && kind != PlanTaskKind.RedGreen)
                .Select(t => new Problem(planFile, t.Line, $"task {t.Id} is {t.Kind!.Value.ToWire()}; the statechart light track builds red-green tasks only for now")),
        ];
    }
}
