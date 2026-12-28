using OmniBuf;
using OmniBuf.Unity;
using OmniBuf.Unity.Math;
using Xunit;

namespace OmniBuf.Unity.Tests;

public sealed class UnityMathCodecTests
{
    [Fact]
    public void Vector2_RoundTripAndNegativeZero()
    {
        var v = new Vector2(-0.0f, 3.5f);
        byte[] wire = OmniBufUnityMath.MarshalVector2(v, new MarshalOptions(selfDescribing: true));
        Vector2 decoded = OmniBufUnityMath.ReadVector2(wire);

        Assert.Equal(BitConverter.SingleToInt32Bits(-0.0f), BitConverter.SingleToInt32Bits(decoded.x));
        Assert.Equal(3.5f, decoded.y);

        Dictionary<string, object?> blind = OmniBufBlind.DecodeBlind(wire);
        Assert.Equal(3.5f, blind["y"]);
    }

    [Fact]
    public void Vector3_Vector4_Quaternion_Color_RoundTrip()
    {
        var v3 = new Vector3(1.25f, -2.5f, 3.75f);
        Assert.Equal(v3, OmniBufUnityMath.ReadVector3(OmniBufUnityMath.MarshalVector3(v3)));

        var v4 = new Vector4(1f, 2f, 3f, 4f);
        Assert.Equal(v4, OmniBufUnityMath.ReadVector4(OmniBufUnityMath.MarshalVector4(v4)));

        var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);
        Assert.Equal(q, OmniBufUnityMath.ReadQuaternion(OmniBufUnityMath.MarshalQuaternion(q)));

        var c = new Color(0.25f, 0.5f, 0.75f, 1.0f);
        Assert.Equal(c, OmniBufUnityMath.ReadColor(OmniBufUnityMath.MarshalColor(c)));
    }

    [Fact]
    public void Color32_RoundTripAndChannelOverflowRejection()
    {
        var c32 = new Color32(12, 34, 56, 255);
        byte[] wire = OmniBufUnityMath.MarshalColor32(c32);
        Assert.Equal(c32, OmniBufUnityMath.ReadColor32(wire));

        var badEnc = new OmniBufEncoder();
        badEnc.WriteUintField(1, 256UL);
        byte[] badWire = badEnc.ToArray();

        Assert.Throws<OmniBufException>(() => OmniBufUnityMath.ReadColor32(badWire));
    }

    [Fact]
    public void BoundsAndRect_RoundTripWithSelfDescribingMetadata()
    {
        var bounds = new Bounds(new Vector3(10f, 20f, 30f), new Vector3(4f, 6f, 8f));
        byte[] boundsWire = OmniBufUnityMath.MarshalBounds(bounds, new MarshalOptions(selfDescribing: true));
        Bounds decodedBounds = OmniBufUnityMath.ReadBounds(boundsWire);
        Assert.Equal(bounds, decodedBounds);

        Dictionary<string, object?> blindBounds = OmniBufBlind.DecodeBlind(boundsWire);
        var centerMap = Assert.IsType<Dictionary<string, object?>>(blindBounds["center"]);
        Assert.Equal(10f, centerMap["x"]);

        var rect = new Rect(-10.5f, 20.5f, 800f, 600f);
        byte[] rectWire = OmniBufUnityMath.MarshalRect(rect, new MarshalOptions(selfDescribing: true));
        Assert.Equal(rect, OmniBufUnityMath.ReadRect(rectWire));
    }
}
