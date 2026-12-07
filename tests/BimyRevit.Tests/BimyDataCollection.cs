using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The session file, the pull cache and the log are process-wide singletons at
/// fixed paths, so the tests that write them run one at a time rather than in
/// xUnit's default class-level parallelism.
/// </summary>
[CollectionDefinition(Name)]
public class BimyDataCollection
{
    public const string Name = "bimy-data";
}
