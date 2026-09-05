using System.Buffers.Binary;
using System.Text;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class EdidIdentityReaderTests
{
    private static byte[] Block(uint serial = 12345, string text = "SERIAL-ABC")
    {
        var bytes = new byte[128];
        new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8, 2), (1 << 10) | (2 << 5) | 3); // ABC
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10, 2), 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), serial);
        bytes[18] = 1;
        bytes[19] = 4;
        bytes[57] = 0xff;
        Encoding.ASCII.GetBytes(text.PadRight(13)).CopyTo(bytes, 59);
        Checksum(bytes);
        return bytes;
    }
    private static void Checksum(byte[] bytes) => bytes[127] = unchecked((byte)-bytes.Take(127).Sum(b => (int)b));

    [TestMethod]
    public void Parses_valid_manufacturer_product_text_and_numeric_serials()
    {
        var result = EdidIdentityReader.Parse(Block())!;
        Assert.AreEqual("ABC", result.Manufacturer);
        Assert.AreEqual("1234", result.Product);
        Assert.AreEqual("SERIAL-ABC", result.SerialNumber);
        Assert.AreEqual("00003039", result.NumericSerial);
        Assert.AreEqual(64, result.EdidHash!.Length);
    }

    [TestMethod]
    public void Rejects_truncated_bad_header_bad_checksum_and_invalid_manufacturer()
    {
        Assert.IsNull(EdidIdentityReader.Parse(null));
        Assert.IsNull(EdidIdentityReader.Parse(new byte[127]));
        var bytes = Block(); bytes[0] = 1; Checksum(bytes);
        Assert.IsNull(EdidIdentityReader.Parse(bytes));
        bytes = Block(); bytes[20]++;
        Assert.IsNull(EdidIdentityReader.Parse(bytes));
        bytes = Block(); bytes[8] = 0; bytes[9] = 0; Checksum(bytes);
        Assert.IsNull(EdidIdentityReader.Parse(bytes));
    }

    [DataTestMethod]
    [DataRow(0u, "00000000")]
    [DataRow(uint.MaxValue, "UNKNOWN")]
    public void Missing_or_placeholder_serials_stay_unknown(uint numeric, string text)
    {
        var result = EdidIdentityReader.Parse(Block(numeric, text))!;
        Assert.IsNull(result.SerialNumber);
        Assert.IsNull(result.NumericSerial);
        Assert.AreEqual("ABC", result.Manufacturer);
    }

    [TestMethod]
    public void Descriptor_newline_terminates_serial_and_timing_descriptor_is_not_text()
    {
        var bytes = Block(text: "ABC\nTRAILER");
        Assert.AreEqual("ABC", EdidIdentityReader.Parse(bytes)!.SerialNumber);
        bytes[54] = 1; Checksum(bytes);
        Assert.IsNull(EdidIdentityReader.Parse(bytes)!.SerialNumber);
    }
}
