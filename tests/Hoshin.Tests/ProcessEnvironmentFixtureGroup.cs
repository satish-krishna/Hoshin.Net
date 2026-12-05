using Xunit;

namespace Hoshin.Tests;

/// <summary>
/// Every test class that sets process environment variables belongs here. Its tests never run in parallel with any other test, so a test that really calls
/// <c>gh</c> or git never sees a fake token another test set.
/// </summary>
[CollectionDefinition("process-environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentFixtureGroup;
