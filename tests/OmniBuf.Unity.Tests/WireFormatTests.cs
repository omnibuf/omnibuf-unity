using OmniBuf;
using Xunit;

namespace OmniBuf.Unity.Tests;

public sealed class WireFormatTests
{
    [Theory]
    [InlineData(0UL, 1)]
    [InlineData(127UL, 1)]
    [InlineData(128UL, 2)]
    [InlineData(16_383UL, 2)]
    [InlineData(16_384UL, 4)]
    [InlineData(536_870_911UL, 4)]
    [InlineData(536_870_912UL, 9)]
    [InlineData(ulong.MaxValue, 9)]
    public void PrefixVarint_BoundaryValues_RoundTripWithExpectedWidth(ulong value, int expectedBytes)
    {
        var enc = new OmniBufEncoder();
        enc.WriteVarint(value);
        byte[] wire = enc.ToArray();

        Assert.Equal(expectedBytes, wire.Length);
        Assert.True(OmniBufDecoder.TryDecodeVarint(wire, out ulong decoded, out int read));
        Assert.Equal(value, decoded);
        Assert.Equal(expectedBytes, read);
    }

    [Theory]
    [InlineData((byte)0x08)]
    [InlineData((byte)0x10)]
    [InlineData((byte)0x80)]
    [InlineData((byte)0xF8)]
    public void PrefixVarint_ReservedMarkers_AreRejected(byte marker)
    {
        byte[] bad = [marker, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(OmniBufDecoder.TryDecodeVarint(bad, out _, out _));

        Assert.Throws<OmniBufException>(() =>
        {
            int pos = 0;
            OmniBufDecoder.ReadVarint(bad, ref pos);
        });
    }

    [Fact]
    public void PrefixVarint_NonMinimalEncoding_IsAccepted()
    {
        // Value 5 encoded in 2 bytes: (5 << 2) | 2 = 0x16, 0x00
        byte[] nonMinimal2 = [0x16, 0x00];
        Assert.True(OmniBufDecoder.TryDecodeVarint(nonMinimal2, out ulong val2, out int read2));
        Assert.Equal(5UL, val2);
        Assert.Equal(2, read2);

        // Value 5 encoded in 9 bytes
        byte[] nonMinimal9 = [0x00, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(OmniBufDecoder.TryDecodeVarint(nonMinimal9, out ulong val9, out int read9));
        Assert.Equal(5UL, val9);
        Assert.Equal(9, read9);
    }

    [Fact]
    public void StrictUtf8_RejectsOverlongSurrogatesAndTruncatedBytes()
    {
        byte[][] invalidPayloads =
        [
            [0xC0, 0x80], // overlong NUL
            [0xED, 0xA0, 0x80], // UTF-16 high surrogate U+D800
            [0xED, 0xBF, 0xBF], // UTF-16 low surrogate U+DFFF
            [0xF4, 0x90, 0x80, 0x80], // > U+10FFFF
            [0xE2, 0x82], // truncated 3-byte sequence
        ];

        foreach (byte[] badUtf8 in invalidPayloads)
        {
            var enc = new OmniBufEncoder();
            enc.WriteTag(1, OmniBufWireType.String);
            enc.WriteVarint((ulong)badUtf8.Length);
            enc.WriteRawBytes(badUtf8);
            byte[] packet = enc.ToArray();

            Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(packet));
        }
    }

    [Fact]
    public void StrictUtf8_EncoderRejectsUnpairedUtf16Surrogate()
    {
        string bad = "\uD800";
        var enc = new OmniBufEncoder();
        Assert.Throws<OmniBufException>(() => enc.WriteStringField(1, bad));
    }

    [Fact]
    public void ContainerBackpatching_Over16KiB_ShiftsTo4ByteLength()
    {
        string big = new('x', 20_000);
        var enc = new OmniBufEncoder();
        enc.BeginSubMsgField(1);
        enc.WriteStringField(1, big);
        enc.EndSubMsg();
        byte[] wire = enc.ToArray();

        OmniBufDecoder.ValidateMessage(wire);
        int pos = 0;
        (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(wire, ref pos);
        Assert.Equal(1u, fnum);
        Assert.Equal(OmniBufWireType.SubMsg, wt);
        ReadOnlySpan<byte> sub = OmniBufDecoder.ReadLenSlice(wire, ref pos);
        Assert.Equal(wire.Length, pos);

        int subPos = 0;
        (uint innerField, OmniBufWireType innerWt) = OmniBufDecoder.ReadTag(sub, ref subPos);
        Assert.Equal(1u, innerField);
        Assert.Equal(OmniBufWireType.String, innerWt);
        Assert.Equal(big, OmniBufDecoder.ReadString(sub, ref subPos));
    }

    [Fact]
    public void MaxNestingDepth32_Allows32AndRejects33()
    {
        byte[] BuildNested(int depth)
        {
            var enc = new OmniBufEncoder(maxDepth: 64);
            for (int i = 0; i < depth; i++)
            {
                enc.BeginSubMsgField(1);
            }

            enc.WriteUintField(1, 42);
            for (int i = 0; i < depth; i++)
            {
                enc.EndSubMsg();
            }

            return enc.ToArray();
        }

        byte[] depth32 = BuildNested(OmniBufConstants.MaxNestingDepth);
        OmniBufDecoder.ValidateMessage(depth32);

        byte[] depth33 = BuildNested(OmniBufConstants.MaxNestingDepth + 1);
        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(depth33));
    }

    [Fact]
    public void WireArrayAndMap_BoolElementsRequireCanonical0Or1()
    {
        var enc = new OmniBufEncoder();
        enc.BeginArrayField(1, OmniBufWireType.BoolFalse, 2);
        enc.WriteRawByte(0x00);
        enc.WriteRawByte(0x02); // non-canonical bool byte
        enc.EndArray();
        byte[] badArr = enc.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(badArr));

        var encMap = new OmniBufEncoder();
        encMap.BeginMapField(1, OmniBufWireType.Uint, OmniBufWireType.BoolFalse, 1);
        encMap.WriteUintValue(1);
        encMap.WriteRawByte(0xFF);
        encMap.EndMap();
        byte[] badMap = encMap.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(badMap));
    }

    [Fact]
    public void WireArrayAndMap_CountZeroWithTrailingBytes_IsRejected()
    {
        var enc = new OmniBufEncoder();
        enc.WriteTag(1, OmniBufWireType.Array);
        enc.BeginContainer();
        enc.WriteRawByte((byte)OmniBufWireType.Uint);
        enc.WriteVarint(0); // count = 0
        enc.WriteRawByte(0x03); // trailing garbage
        enc.EndContainer();
        byte[] badArr = enc.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(badArr));

        var encMap = new OmniBufEncoder();
        encMap.WriteTag(1, OmniBufWireType.Map);
        encMap.BeginContainer();
        encMap.WriteRawByte((byte)OmniBufWireType.Uint);
        encMap.WriteRawByte((byte)OmniBufWireType.Uint);
        encMap.WriteVarint(0); // count = 0
        encMap.WriteRawByte(0x03); // trailing garbage
        encMap.EndContainer();
        byte[] badMap = encMap.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(badMap));
    }

    [Fact]
    public void WireExtended_RequiresMandatory1ByteSubtypeHeader()
    {
        var validEnc = new OmniBufEncoder();
        validEnc.WriteExtendedField(1, 0x01, ReadOnlySpan<byte>.Empty);
        OmniBufDecoder.ValidateMessage(validEnc.ToArray());

        // Zero-byte WireExtended payload MUST fail validation
        var badEnc = new OmniBufEncoder();
        badEnc.WriteTag(1, OmniBufWireType.Extended);
        badEnc.WriteVarint(0);
        byte[] bad = badEnc.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(bad));
    }

    [Fact]
    public void Field0_NonSubMsgWireType_IsRejected()
    {
        // Tag for field #0 with WireUint (0): (0 << 4) | 0 = 0, varint(0) = 0x01
        byte[] badField0 = [0x01, 0x01];
        Assert.Throws<OmniBufException>(() => OmniBufDecoder.ValidateMessage(badField0));
    }
}
