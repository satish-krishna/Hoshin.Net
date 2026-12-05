namespace Hoshin.Workflows.Contracts;

/// <summary>
/// How a Kata run ended, which the Workbench sends as the payload of <c>kata.done</c> under <c>kata</c>. It is a hint to look at git, not a verdict.
/// The wire form is camelCase JSON; the schema is <c>kata-outcome.schema.json</c>.
/// </summary>
/// <param name="Key">The <see cref="RunRequest.Key"/> of the run that ended.</param>
/// <param name="ExitCode">The Kata run's exit code.</param>
/// <param name="Asked">Whether the run tried to ask a question.</param>
/// <param name="Summary">The agent's closing summary, when it gave one.</param>
public sealed record KataOutcome(string Key, int ExitCode, bool Asked, string? Summary);
