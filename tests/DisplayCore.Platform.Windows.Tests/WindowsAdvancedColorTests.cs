using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsAdvancedColorTests
{
    [TestMethod]
    public void Documented_packets_match_the_installed_windows_sdk()
    {
        Assert.AreEqual(36, Marshal.SizeOf<CcdNative.AdvancedColorInfo2>());
        Assert.AreEqual(24, Marshal.SizeOf<CcdNative.SdrWhiteLevel>());
    }

    [TestMethod]
    public void Split_api_distinguishes_supported_hdr_that_is_off()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0x51, 0));

        Assert.IsTrue(result.IsKnown);
        Assert.AreEqual(true, result.HdrSupported);
        Assert.AreEqual(false, result.HdrEnabled);
        Assert.IsTrue(result.WideColorSupported);
        Assert.AreEqual(AdvancedColorMode.Sdr, result.ActiveMode);
        Assert.IsFalse(result.CanSetHdr);
    }

    [TestMethod]
    public void Split_api_reports_hdr_unsupported_without_guessing_from_bit_depth()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0, 0));

        Assert.IsTrue(result.IsKnown);
        Assert.AreEqual(false, result.HdrSupported);
        Assert.AreEqual(false, result.HdrEnabled);
        Assert.AreEqual((uint)10, result.BitsPerColorChannel);
        Assert.AreEqual(AdvancedColorMode.Sdr, result.ActiveMode);
        Assert.IsFalse(result.CanSetHdr);
    }

    [TestMethod]
    public void Split_api_reports_hdr_on_without_enabling_editing()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0x73, 2));

        Assert.AreEqual(true, result.HdrSupported);
        Assert.AreEqual(true, result.HdrEnabled);
        Assert.AreEqual(AdvancedColorMode.Hdr, result.ActiveMode);
        Assert.AreEqual("HDR / scRGB", result.ColorSpace);
        Assert.IsFalse(result.CanSetHdr);
    }

    [TestMethod]
    public void Split_api_keeps_wide_color_distinct_from_hdr()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0xC3, 1));

        Assert.AreEqual(false, result.HdrSupported);
        Assert.AreEqual(false, result.HdrEnabled);
        Assert.AreEqual(true, result.WideColorEnabled);
        Assert.AreEqual(AdvancedColorMode.WideColorGamut, result.ActiveMode);
    }

    [TestMethod]
    public void Legacy_api_never_claims_hdr_state()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0x7, null, split: false));

        Assert.IsTrue(result.IsKnown);
        Assert.IsNull(result.HdrSupported);
        Assert.IsNull(result.HdrEnabled);
        Assert.AreEqual(AdvancedColorMode.WideColorGamut, result.ActiveMode);
        Assert.IsFalse(result.CanSetHdr);
    }

    [TestMethod]
    public void Missing_route_is_unknown_and_fails_closed()
    {
        var result = WindowsAdvancedColorService.Map(null);

        Assert.IsFalse(result.IsKnown);
        Assert.IsNull(result.HdrSupported);
        Assert.IsNull(result.HdrEnabled);
        Assert.IsFalse(result.CanSetHdr);
    }

    [TestMethod]
    public void Sdr_white_level_uses_the_documented_eighty_nit_basis()
    {
        var result = WindowsAdvancedColorService.Map(Probe(0x51, 0, white: 2537));

        Assert.AreEqual((uint)203, result.SdrWhiteLevelNits);
        Assert.AreEqual((uint)10, result.BitsPerColorChannel);
        Assert.AreEqual("RGB", result.ColorEncoding);
    }

    private static WindowsAdvancedColorProbe Probe(uint flags, uint? mode,
        bool split = true, uint white = 1000) =>
        new(split, flags, 0, 10, mode, white, "adapter|target|monitor");
}
