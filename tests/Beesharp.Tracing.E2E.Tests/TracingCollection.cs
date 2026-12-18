namespace Beesharp.Tracing.E2E.Tests;

/// <summary>One Aspire stack for all tracing E2E test classes: Aspire 17 builds the projects in a coordinated build, so two stacks must not start in parallel.</summary>
[CollectionDefinition(Name)]
public sealed class TracingCollection : ICollectionFixture<TracingStack>
{
    public const string Name = "Tracing";
}
