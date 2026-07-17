using Xunit;

namespace AIGateKeeper.Api.Tests;

public class IpMaskTests
{
    [Theory]
    [InlineData("203.0.113.42", "203.0.113.xxx")]
    [InlineData("::ffff:192.0.2.7", "192.0.2.xxx")]
    public void MasksIpWithoutExposingHost(string input, string expected) => Assert.Equal(expected, IpMask.Mask(input));

    [Fact]
    public void InvalidIpIsUnknown() => Assert.Equal("unknown", IpMask.Mask("not-an-ip"));
}
