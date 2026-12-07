using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

public class HexColorTests
{
    [Theory]
    [InlineData("#aabbcc", 0xAA, 0xBB, 0xCC)]
    [InlineData("aabbcc", 0xAA, 0xBB, 0xCC)]
    [InlineData("#AABBCC", 0xAA, 0xBB, 0xCC)]
    [InlineData("  #aabbcc  ", 0xAA, 0xBB, 0xCC)]
    [InlineData("#abc", 0xAA, 0xBB, 0xCC)]              // CSS shorthand
    [InlineData("#0f8", 0x00, 0xFF, 0x88)]
    [InlineData("#aabbcc80", 0xAA, 0xBB, 0xCC)]          // alpha rides in its own field
    [InlineData("#000000", 0, 0, 0)]
    public void ParsesWhatTheAppEmits(string value, int r, int g, int b)
    {
        Assert.True(HexColor.TryParse(value, out var red, out var green, out var blue));
        Assert.Equal((r, g, b), (red, green, blue));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#")]
    [InlineData("red")]
    [InlineData("#12345")]        // neither 3, 6 nor 8 digits
    [InlineData("#gg0000")]
    [InlineData("rgb(1,2,3)")]
    public void RefusesWhatItCannotRead(string? value)
    {
        Assert.False(HexColor.TryParse(value, out var r, out var g, out var b));
        Assert.Equal((0, 0, 0), (r, g, b));
    }

    [Theory]
    [InlineData("#abc", "#aabbcc")]
    [InlineData("AABBCC", "#aabbcc")]
    [InlineData("#AaBbCc", "#aabbcc")]
    public void NormalizesToOneSpelling(string value, string expected)
        => Assert.Equal(expected, HexColor.Normalize(value));

    [Fact]
    public void NormalizesNothingItCannotParse()
        => Assert.Null(HexColor.Normalize("chartreuse"));
}
