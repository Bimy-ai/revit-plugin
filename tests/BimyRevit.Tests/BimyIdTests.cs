using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// What the picker's paste field accepts. People paste the browser's address
/// bar far more often than a bare id, so the question each case answers is
/// "would a user who did the obvious thing get their project?".
/// </summary>
public class BimyIdTests
{
    private const string Id = "507f1f77bcf86cd799439011";

    [Theory]
    [InlineData("507f1f77bcf86cd799439011")]
    [InlineData("507F1F77BCF86CD799439011")]            // id, shouting
    [InlineData("  507f1f77bcf86cd799439011  ")]        // id, pasted with the newline
    [InlineData("https://bimy.app/projects/507f1f77bcf86cd799439011")]
    [InlineData("https://bimy.app/projects/507F1F77BCF86CD799439011/regulations")]
    [InlineData("https://sandbox.bimy.dev/api/data/507f1f77bcf86cd799439011")]
    [InlineData("https://bimy.app/projects/507f1f77bcf86cd799439011?tab=plan#floor-2")]
    [InlineData("the project is at /projects/507f1f77bcf86cd799439011.")]
    public void FindsTheId(string pasted)
        => Assert.Equal(Id, BimyId.Extract(pasted));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("507f1f77bcf86cd79943901")]                    // 23 characters
    [InlineData("507f1f77bcf86cd7994390111")]                  // 25 — not an id, so not a guess
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")]           // a 32-hex hash is not a project
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzz")]                   // right length, not hex
    [InlineData("https://bimy.app/projects")]
    public void FindsNothingToGuessAt(string? pasted)
        => Assert.Null(BimyId.Extract(pasted));

    [Fact]
    public void TakesTheFirstIdWhenAUrlCarriesTwo()
        => Assert.Equal(Id, BimyId.Extract(
            "https://bimy.app/projects/507f1f77bcf86cd799439011/compare/607f1f77bcf86cd799439022"));
}
