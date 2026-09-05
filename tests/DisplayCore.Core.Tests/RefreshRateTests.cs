using DisplayCore.Core.Displays;

namespace DisplayCore.Core.Tests;

[TestClass]
public sealed class RefreshRateTests
{
    [TestMethod]
    public void Fractional_refresh_is_not_truncated()
        => Assert.AreEqual(59.94005994, new RefreshRate(60000, 1001).Hertz!.Value, 0.00000001);

    [DataTestMethod]
    [DataRow(0u, 1u)]
    [DataRow(60u, 0u)]
    [DataRow(0u, 0u)]
    public void Invalid_refresh_is_unknown(uint numerator, uint denominator)
        => Assert.IsNull(new RefreshRate(numerator, denominator).Hertz);
}
