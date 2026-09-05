using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Displays;

internal static class EdidIdentityReader
{
    internal static DisplayIdentityEvidence? Parse(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 128 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 })
            || bytes.Take(128).Sum(b => (int)b) % 256 != 0 || bytes[18] != 1) return null;
        var manufacturerId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(8, 2));
        var letters = new[] { (manufacturerId >> 10) & 31, (manufacturerId >> 5) & 31, manufacturerId & 31 };
        if (letters.Any(c => c is < 1 or > 26)) return null;
        var numeric = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4));
        string? serial = null;
        for (var offset = 54; offset <= 108; offset += 18)
        {
            if (bytes[offset] != 0 || bytes[offset + 1] != 0 || bytes[offset + 2] != 0 || bytes[offset + 3] != 0xff || bytes[offset + 4] != 0) continue;
            var text = bytes.AsSpan(offset + 5, 13);
            var terminator = text.IndexOf((byte)10);
            if (terminator >= 0) text = text[..terminator];
            if (text.ToArray().Any(b => b is < 32 or > 126)) continue;
            var value = DisplayIdentityEvidence.NormalizeSerial(Encoding.ASCII.GetString(text));
            if (serial is not null && value is not null && serial != value) return null;
            serial = value;
        }
        return new()
        {
            Manufacturer = new string(letters.Select(c => (char)('A' + c - 1)).ToArray()),
            Product = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10, 2)).ToString("X4"),
            SerialNumber = serial,
            NumericSerial = numeric is 0 or uint.MaxValue ? null : numeric.ToString("X8"),
            EdidHash = Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, 128)))
        };
    }
}
