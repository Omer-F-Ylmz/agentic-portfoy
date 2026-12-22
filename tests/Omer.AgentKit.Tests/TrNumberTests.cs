using Omer.AgentKit;

namespace Omer.AgentKit.Tests;

public class TrNumberTests
{
    [Theory]
    [InlineData("12.500", 12500)]
    [InlineData("12.500,75", 12500.75)]
    [InlineData("1.250.000", 1250000)]
    [InlineData("12500", 12500)]
    [InlineData("12500.5", 12500.5)]
    [InlineData("12,5", 12.5)]
    [InlineData("12.5", 12.5)]
    [InlineData("₺ 3.400 TL", 3400)]
    [InlineData("%20", 20)]
    [InlineData("-1.000", -1000)]
    [InlineData("0.500", 0.5)]
    [InlineData("0.125", 0.125)]
    public void Parses_turkish_and_invariant_formats(string input, decimal expected)
    {
        Assert.True(TrNumber.TryParse(input, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData(null)]
    public void Rejects_invalid(string? input) => Assert.False(TrNumber.TryParse(input, out _));
}
