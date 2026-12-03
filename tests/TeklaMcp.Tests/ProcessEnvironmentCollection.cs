namespace TeklaMcp.Tests;

/// <summary>
/// Tests that change process environment variables (TEKLA_MCP_*) run one at a time: the variables are process-wide,
/// so two such classes running in parallel would see each other's values.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "Process environment";
}
