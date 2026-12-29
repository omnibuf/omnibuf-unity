using OmniBuf;
using Xunit;

namespace OmniBuf.Unity.Tests;

public sealed class SimdPrimitivesTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(129)]
    [InlineData(300)]
    public void IsAsciiSimd_ValidAndInvalidAtEveryBoundary(int length)
    {
        var buf = new byte[length];
        for (int i = 0; i < length; i++)
        {
            buf[i] = (byte)('a' + (i % 26));
        }

        Assert.True(OmniBufSimd.IsAsciiSimd(buf));

        if (length > 0)
        {
            buf[length - 1] = 0x80;
            Assert.False(OmniBufSimd.IsAsciiSimd(buf));

            buf[length - 1] = (byte)'z';
            buf[0] = 0xFF;
            Assert.False(OmniBufSimd.IsAsciiSimd(buf));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(65)]
    [InlineData(200)]
    public void AllValidBoolBytesSimd_Accepts01AndRejectsInvalid(int length)
    {
        var buf = new byte[length];
        for (int i = 0; i < length; i++)
        {
            buf[i] = (byte)(i & 1);
        }

        Assert.True(OmniBufSimd.AllValidBoolBytesSimd(buf));

        if (length > 0)
        {
            buf[length / 2] = 2;
            Assert.False(OmniBufSimd.AllValidBoolBytesSimd(buf));
        }
    }

    [Fact]
    public void OneByteVarintsSimd_EncodeValidateAndDecode_RoundTrip()
    {
        const int count = 135;
        var input = new uint[count];
        for (int i = 0; i < count; i++)
        {
            input[i] = (uint)(i % 128);
        }

        var encoded = new byte[count];
        int encCount = OmniBufSimd.Encode1ByteVarintsU32Simd(input, encoded);
        Assert.True(encCount >= 128);
        for (int i = encCount; i < count; i++)
        {
            encoded[i] = (byte)((input[i] << 1) | 1u);
        }

        int validPrefix = OmniBufSimd.Validate1ByteVarintsSimd(encoded, count);
        Assert.True(validPrefix >= 128);

        var decoded = new uint[count];
        int decCount = OmniBufSimd.Decode1ByteVarintsU32Simd(encoded, decoded);
        Assert.True(decCount >= 128);
        for (int i = 0; i < decCount; i++)
        {
            Assert.Equal(input[i], decoded[i]);
        }

        // Verify stop on 2-byte varint marker (low bit 0)
        encoded[20] = 0x02;
        Assert.True(OmniBufSimd.Validate1ByteVarintsSimd(encoded, count) <= 20);
        Assert.True(OmniBufSimd.Decode1ByteVarintsU32Simd(encoded, decoded) <= 20);
    }

    [Fact]
    public void Decode1ByteVarintsI32Simd_DecodesZigZagValues()
    {
        const int count = 64;
        var expected = new int[count];
        var encoded = new byte[count];
        for (int i = 0; i < count; i++)
        {
            int val = (i % 2 == 0) ? (i / 2) : -(i / 2 + 1);
            expected[i] = val;
            uint zz = OmniBufConstants.ZigZagEncode32(val);
            encoded[i] = (byte)((zz << 1) | 1u);
        }

        var decoded = new int[count];
        int n = OmniBufSimd.Decode1ByteVarintsI32Simd(encoded, decoded);
        Assert.Equal(count, n);
        Assert.Equal(expected, decoded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(100)]
    [InlineData(127)]
    [InlineData(200)]
    public void TryNarrowAsciiRef_DoesNotCorruptMiddleCharsOrBypassSurrogates(int len)
    {
        var enc = new OmniBufEncoder(512);
        enc.WriteStringField(1u, new string('Z', 220));
        enc.Reset();

        char[] asciiChars = new char[len];
        for (int i = 0; i < len; i++)
        {
            asciiChars[i] = (char)('a' + (i % 26));
        }

        string ascii = new(asciiChars);
        enc.WriteStringField(1u, ascii);
        byte[] asciiWire = enc.ToArray();
        Assert.True(OmniBufOpaque.TryReadString(asciiWire, 1u, out string decodedAscii));
        Assert.Equal(ascii, decodedAscii);

        if (len >= 9)
        {
            int[] probeIndices = [4, len / 2, len - 5];
            foreach (int idx in probeIndices)
            {
                char[] nonAsciiChars = (char[])asciiChars.Clone();
                nonAsciiChars[idx] = '\u00E9';
                string nonAscii = new(nonAsciiChars);

                enc.Reset();
                enc.WriteStringField(1u, new string('X', 220));
                enc.Reset();
                enc.WriteStringField(1u, nonAscii);
                byte[] nonAsciiWire = enc.ToArray();
                Assert.True(OmniBufOpaque.TryReadString(nonAsciiWire, 1u, out string decodedNonAscii));
                Assert.Equal(nonAscii, decodedNonAscii);

                char[] surrogateChars = (char[])asciiChars.Clone();
                surrogateChars[idx] = '\uD800';
                string badSurrogate = new(surrogateChars);

                enc.Reset();
                Assert.Throws<OmniBufException>(() => enc.WriteStringField(1u, badSurrogate));
            }
        }
    }
}
