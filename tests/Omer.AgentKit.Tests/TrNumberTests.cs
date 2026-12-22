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
    [InlineData("0,125", 0.125)]
    [InlineData("1234,567", 1234.567)]
    [InlineData("1250 lira", 1250)]
    [InlineData("1.250 LİRA", 1250)]
    [InlineData("1.250 Türk Lirası", 1250)]
    [InlineData("TL 1.250,75", 1250.75)]
    [InlineData("1.250,75 TRY", 1250.75)]
    [InlineData("1.250,-", 1250)]
    [InlineData("1.250,- TL", 1250)]
    [InlineData("1'250,75", 1250.75)]
    [InlineData("1 250 000,75", 1250000.75)]
    [InlineData("1,250.75", 1250.75)]
    [InlineData("1,250,000", 1250000)]
    [InlineData("yüzde 20", 20)]
    [InlineData("- 12,5", -12.5)]
    [InlineData("−1.000", -1000)]
    public void Parses_turkish_and_invariant_formats(string input, decimal expected)
    {
        Assert.True(TrNumber.TryParse(input, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData(null)]
    [InlineData("12.5,00")]
    [InlineData("1.25,50")]
    [InlineData("1.250.75")]
    [InlineData("1'250.000,5")]
    [InlineData("12 50")]
    [InlineData("1250-")]
    [InlineData("12 bin")]
    [InlineData("1.250,75,10")]
    [InlineData("١٢٥٠")]
    [InlineData("99999999999999999999999999999999")]
    public void Rejects_invalid(string? input) => Assert.False(TrNumber.TryParse(input, out _));

    /// <summary>An amount read a thousand times too small went through silently before the crowd test found it.</summary>
    [Theory]
    [InlineData("81,210", "81.210 mi, 81,21 mi")]
    [InlineData("249,000 TL", "249.000 mi, 249 mi")]
    [InlineData("-1,250", "-1.250 mi, -1,25 mi")]
    public void A_number_with_two_readings_is_refused_and_both_are_named(string input, string readings)
    {
        Assert.False(TrNumber.TryParse(input, out _));
        Assert.Contains(readings, TrNumber.Problem(input), StringComparison.Ordinal);
        Assert.Contains(readings, Assert.Throws<FormatException>(() => TrNumber.Parse(input)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_it_writes_it_reads_back()
    {
        for (var kurus = -3_000_000_000m; kurus < 3_000_000_000m; kurus += 333_667.0m)
        {
            var value = kurus / 100;
            Assert.True(TrNumber.TryParse(TrNumber.Format(value), out var back), TrNumber.Format(value));
            Assert.Equal(value, back);
        }
    }
}
