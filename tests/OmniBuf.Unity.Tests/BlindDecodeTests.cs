using OmniBuf;
using Xunit;

namespace OmniBuf.Unity.Tests;

public sealed class BlindDecodeTests
{
    [Fact]
    public void DecodeBlind_TrailingField0_ResolvesEarlierFields()
    {
        var enc = new OmniBufEncoder();
        enc.WriteUintField(1, 42UL);
        enc.WriteStringField(2, "unity");

        var meta = new SchemaMeta
        {
            TypeName = "TrailingMetaSample",
            Fields = new Dictionary<uint, string>
            {
                [1u] = "id",
                [2u] = "engine",
            },
        };
        SchemaMeta.WriteField0(enc, meta);
        byte[] wire = enc.ToArray();

        Dictionary<string, object?> decoded = OmniBufBlind.DecodeBlind(wire);
        Assert.Equal(42UL, decoded["id"]);
        Assert.Equal("unity", decoded["engine"]);
    }

    [Fact]
    public void DecodeBlindJson_CanonicalFloatFormattingAndNegativeZero()
    {
        var enc = new OmniBufEncoder();
        enc.WriteFloat64Field(1, 1e-5d);
        enc.WriteFloat64Field(2, -0.0d);
        enc.WriteFloat64Field(3, 1.5e7d);
        byte[] wire = enc.ToArray();

        string json = OmniBufBlind.DecodeBlindJson(wire);
        Assert.Equal("{\"field_1\":0.00001,\"field_2\":-0,\"field_3\":15000000}", json);
    }

    [Fact]
    public void DecodeBlindJson_NonFiniteFloat_ThrowsByDefaultAndFallsBackWhenEnabled()
    {
        var enc = new OmniBufEncoder();
        enc.WriteFloat32Field(1, float.NaN);
        byte[] wire = enc.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufBlind.DecodeBlindJson(wire, fallbackOnNonFinite: false));
        Assert.Equal("{}", OmniBufBlind.DecodeBlindJson(wire, fallbackOnNonFinite: true));
    }

    [Fact]
    public void DecodeBlind_FieldNameCollisionAndWireShapeChange_AreRejected()
    {
        var encCollision = new OmniBufEncoder();
        SchemaMeta.WriteField0(encCollision, new SchemaMeta
        {
            Fields = new Dictionary<uint, string> { [1u] = "dup", [2u] = "dup" },
        });
        encCollision.WriteUintField(1, 1UL);
        encCollision.WriteUintField(2, 2UL);
        Assert.Throws<OmniBufException>(() => OmniBufBlind.DecodeBlind(encCollision.ToArray()));

        var encShapeChange = new OmniBufEncoder();
        encShapeChange.WriteUintField(1, 10UL);
        encShapeChange.WriteStringField(1, "changed");
        Assert.Throws<OmniBufException>(() => OmniBufBlind.DecodeBlind(encShapeChange.ToArray()));
    }

    [Fact]
    public void DecodeBlind_RejectsWireExtended()
    {
        var enc = new OmniBufEncoder();
        enc.WriteExtendedField(1, 0x05, [0xAA, 0xBB]);
        Assert.Throws<OmniBufException>(() => OmniBufBlind.DecodeBlind(enc.ToArray()));
    }
}
