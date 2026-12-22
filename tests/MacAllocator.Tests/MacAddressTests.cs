using MacAllocator.Domain;
using Xunit;

namespace MacAllocator.Tests;

public sealed class MacAddressTests
{
    [Theory]
    [InlineData("00:11:22:aa:bb:cc")]
    [InlineData("00-11-22-AA-BB-CC")]
    [InlineData("001122aabbcc")]
    public void TryParse_NormalizesSupportedFormats(string input)
    {
        Assert.True(MacAddress.TryParse(input, out var address));
        Assert.Equal(0x001122AABBCC, address.Value);
        Assert.Equal("00:11:22:AA:BB:CC", address.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00:11:22")]
    [InlineData("00:11-22:33:44:55")]
    [InlineData("00:11:22:33:44:GG")]
    [InlineData(" 001122334455")]
    [InlineData("00112233445566")]
    [InlineData("00::11:22:33:44:55")]
    public void TryParse_RejectsMalformedAddresses(string? input)
    {
        Assert.False(MacAddress.TryParse(input, out _));
    }

    [Theory]
    [InlineData(0L, "00:00:00:00:00:00")]
    [InlineData(MacAddress.MaxValue, "FF:FF:FF:FF:FF:FF")]
    public void NumericConversion_PreservesBoundaryValues(long value, string expected)
    {
        var address = new MacAddress(value);
        Assert.Equal(expected, address.ToString());
        Assert.True(MacAddress.TryParse(address.ToString(), out var parsed));
        Assert.Equal(address, parsed);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(MacAddress.MaxValue + 1)]
    public void Constructor_RejectsValuesOutside48Bits(long value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MacAddress(value));
    }

    [Theory]
    [InlineData("00:11:22:00:00:00", 24, "00:11:22:FF:FF:FF", 16777216L)]
    [InlineData("00:11:22:A0:00:00", 28, "00:11:22:AF:FF:FF", 1048576L)]
    [InlineData("00:11:22:AB:C0:00", 36, "00:11:22:AB:CF:FF", 4096L)]
    [InlineData("FC:FF:FF:FF:F0:00", 36, "FC:FF:FF:FF:FF:FF", 4096L)]
    public void TryGetRange_CalculatesIeeeBlockBoundaries(
        string input, int prefixLength, string expectedEnd, long expectedCapacity)
    {
        Assert.True(MacAddress.TryParse(input, out var address));
        Assert.True(IeeeAddressBlock.TryGetRange(address, prefixLength, out var end, out _));
        Assert.Equal(expectedEnd, new MacAddress(end).ToString());
        Assert.Equal(expectedCapacity, end - address.Value + 1);
    }

    [Theory]
    [InlineData("00:11:22:00:00:01", 24)]
    [InlineData("00:11:22:A1:00:00", 28)]
    [InlineData("00:11:22:AB:C1:00", 36)]
    [InlineData("02:11:22:00:00:00", 24)]
    [InlineData("01:11:22:00:00:00", 24)]
    [InlineData("03:11:22:00:00:00", 24)]
    [InlineData("00:11:22:00:00:00", 32)]
    [InlineData("00:11:22:00:00:00", -1)]
    public void TryGetRange_RejectsMisalignmentLocalMulticastAndUnsupportedLengths(string input, int prefixLength)
    {
        Assert.True(MacAddress.TryParse(input, out var address));
        Assert.False(IeeeAddressBlock.TryGetRange(address, prefixLength, out _, out var error));
        Assert.NotEmpty(error);
    }
}
