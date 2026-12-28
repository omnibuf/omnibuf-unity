using OmniBuf;
using OmniBuf.Unity.Conformance;
using Xunit;

namespace OmniBuf.Unity.Tests;

public sealed class OpaqueSpliceTests
{
    private static UnityPeerUpdate CreateSamplePeer() => new()
    {
        Asn = 64512u,
        RouterId = "edge-rtr-fra01",
        Active = true,
        UptimeSec = 1000UL,
        RssiDbm = -62,
        CpuLoad = 0.42875d,
        Tags = new List<string> { "tier1", "ebgp" },
        Prefixes = new List<uint> { 10u, 20u },
        Location = new UnityLocation
        {
            Region = "eu-central-1",
            Datacenter = "FR5",
            City = "Frankfurt",
            Rack = 42u,
            Latitude = 50.1109f,
            Longitude = 8.6821f,
        },
        Neighbors = new List<UnityNeighbor>
        {
            new() { PeerAsn = 3356u, Router = "ae0.fra1", LatencyUs = 850u, Established = true },
        },
        Sequence = 42UL,
    };

    [Fact]
    public void OpaquePeerUpdate_HeaderHopAndGrowShrinkSplice_WorkCorrectly()
    {
        byte[] wire = UnityPeerUpdate.MarshalOmniBuf(CreateSamplePeer());
        var op = new OpaqueUnityPeerUpdate(wire);

        Assert.Equal("Frankfurt", op.GetLocationCity());
        Assert.Equal(64512u, op.Asn);
        Assert.Equal(42UL, op.Sequence);

        // Grow location datacenter beyond 16 KiB
        UnityLocation loc = op.Location!;
        loc.Datacenter = new string('g', 20_000);
        op.Location = loc;
        op.Sequence = 43UL;

        byte[] grown = op.MarshalOmniBuf();
        Assert.True(grown.Length > 20_000);
        UnityPeerUpdate decodedGrown = UnityPeerUpdate.UnmarshalOmniBuf(grown);
        Assert.Equal(20_000, decodedGrown.Location!.Datacenter.Length);
        Assert.Equal(43UL, decodedGrown.Sequence);
        Assert.Equal("Frankfurt", decodedGrown.Location.City);
        Assert.Single(decodedGrown.Neighbors);

        // Shrink back down
        var opShrink = new OpaqueUnityPeerUpdate(grown);
        UnityLocation smallLoc = opShrink.Location!;
        smallLoc.Datacenter = "s";
        opShrink.Location = smallLoc;
        byte[] shrunk = opShrink.MarshalOmniBuf();

        Assert.True(shrunk.Length < grown.Length);
        Assert.Equal("s", UnityPeerUpdate.UnmarshalOmniBuf(shrunk).Location!.Datacenter);
    }

    [Fact]
    public void SpliceFields_AliasedPrefix_PreservesPrefixAndDoesNotMutateInput()
    {
        byte[] packet = UnityPeerUpdate.MarshalOmniBuf(CreateSamplePeer());
        byte[] expectedTail = OmniBufOpaque.SpliceFields(
            packet,
            1UL << 11,
            null,
            static (enc, fnum) => enc.WriteUintField(fnum, 999_999UL));

        byte[] prefix = [0xA5, 0xA5, 0xA5];
        var backing = new byte[prefix.Length + packet.Length + 64];
        Buffer.BlockCopy(prefix, 0, backing, 0, prefix.Length);
        Buffer.BlockCopy(packet, 0, backing, prefix.Length, packet.Length);

        byte[] got = OmniBufOpaque.SpliceFields(
            new ArraySegment<byte>(backing, 0, prefix.Length),
            new ArraySegment<byte>(backing, prefix.Length, packet.Length),
            1UL << 11,
            null,
            static (enc, fnum) => enc.WriteUintField(fnum, 999_999UL));

        Assert.True(got.AsSpan(0, prefix.Length).SequenceEqual(prefix));
        Assert.True(got.AsSpan(prefix.Length).SequenceEqual(expectedTail));
        Assert.True(backing.AsSpan(prefix.Length, packet.Length).SequenceEqual(packet));
    }

    [Fact]
    public void TrySpliceFields_FailClosedOnInvalidUtf8InUntouchedField()
    {
        var enc = new OmniBufEncoder();
        enc.WriteUintField(1, 10UL);
        enc.WriteTag(2, OmniBufWireType.String);
        enc.WriteVarint(2);
        enc.WriteRawBytes([0xC0, 0x80]); // invalid UTF-8
        byte[] corrupt = enc.ToArray();

        bool ok = OmniBufOpaque.TrySpliceFields(
            corrupt,
            1UL << 1,
            null,
            0,
            static (_, e, fn) => e.WriteUintField(fn, 20UL),
            out _,
            out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
    }
}
