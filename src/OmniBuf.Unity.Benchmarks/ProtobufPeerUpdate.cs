using Google.Protobuf;
using Google.Protobuf.Collections;
using Google.Protobuf.Reflection;

namespace OmniBuf.Unity.Benchmarks;

/// <summary>
/// Standard Google.Protobuf wire codec matching omnibuf/bench/peer.proto (341-byte sample wire parity).
/// Referenced only by the benchmark harness so OmniBuf.Unity.Core stays zero-dependency.
/// </summary>
public sealed class PbLocation : IMessage<PbLocation>
{
    public static MessageParser<PbLocation> Parser { get; } = new(() => new PbLocation());

    public MessageDescriptor Descriptor => throw new NotSupportedException();

    public string Region { get; set; } = string.Empty;
    public string Datacenter { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public uint Rack { get; set; }
    public float Latitude { get; set; }
    public float Longitude { get; set; }

    public PbLocation Clone() => new()
    {
        Region = Region,
        Datacenter = Datacenter,
        City = City,
        Rack = Rack,
        Latitude = Latitude,
        Longitude = Longitude,
    };

    public bool Equals(PbLocation? other) =>
        other is not null
        && Region == other.Region
        && Datacenter == other.Datacenter
        && City == other.City
        && Rack == other.Rack
        && Latitude == other.Latitude
        && Longitude == other.Longitude;

    public override bool Equals(object? obj) => obj is PbLocation other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Region, Datacenter, City, Rack, Latitude, Longitude);

    public int CalculateSize()
    {
        int size = 0;
        if (Region.Length != 0) size += 1 + CodedOutputStream.ComputeStringSize(Region);
        if (Datacenter.Length != 0) size += 1 + CodedOutputStream.ComputeStringSize(Datacenter);
        if (City.Length != 0) size += 1 + CodedOutputStream.ComputeStringSize(City);
        if (Rack != 0) size += 1 + CodedOutputStream.ComputeUInt32Size(Rack);
        if (Latitude != 0f) size += 1 + 4;
        if (Longitude != 0f) size += 1 + 4;
        return size;
    }

    public void WriteTo(CodedOutputStream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (Region.Length != 0) { output.WriteRawTag(10); output.WriteString(Region); }
        if (Datacenter.Length != 0) { output.WriteRawTag(18); output.WriteString(Datacenter); }
        if (City.Length != 0) { output.WriteRawTag(26); output.WriteString(City); }
        if (Rack != 0) { output.WriteRawTag(32); output.WriteUInt32(Rack); }
        if (Latitude != 0f) { output.WriteRawTag(45); output.WriteFloat(Latitude); }
        if (Longitude != 0f) { output.WriteRawTag(53); output.WriteFloat(Longitude); }
    }

    public void MergeFrom(PbLocation message)
    {
        if (message is null) return;
        if (message.Region.Length != 0) Region = message.Region;
        if (message.Datacenter.Length != 0) Datacenter = message.Datacenter;
        if (message.City.Length != 0) City = message.City;
        if (message.Rack != 0) Rack = message.Rack;
        if (message.Latitude != 0f) Latitude = message.Latitude;
        if (message.Longitude != 0f) Longitude = message.Longitude;
    }

    public void MergeFrom(CodedInputStream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            switch (tag)
            {
                case 10: Region = input.ReadString(); break;
                case 18: Datacenter = input.ReadString(); break;
                case 26: City = input.ReadString(); break;
                case 32: Rack = input.ReadUInt32(); break;
                case 45: Latitude = input.ReadFloat(); break;
                case 53: Longitude = input.ReadFloat(); break;
                default: input.SkipLastField(); break;
            }
        }
    }
}

public sealed class PbNeighbor : IMessage<PbNeighbor>
{
    public static MessageParser<PbNeighbor> Parser { get; } = new(() => new PbNeighbor());

    public MessageDescriptor Descriptor => throw new NotSupportedException();

    public uint PeerAsn { get; set; }
    public string Router { get; set; } = string.Empty;
    public uint LatencyUs { get; set; }
    public bool Established { get; set; }

    public PbNeighbor Clone() => new()
    {
        PeerAsn = PeerAsn,
        Router = Router,
        LatencyUs = LatencyUs,
        Established = Established,
    };

    public bool Equals(PbNeighbor? other) =>
        other is not null
        && PeerAsn == other.PeerAsn
        && Router == other.Router
        && LatencyUs == other.LatencyUs
        && Established == other.Established;

    public override bool Equals(object? obj) => obj is PbNeighbor other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(PeerAsn, Router, LatencyUs, Established);

    public int CalculateSize()
    {
        int size = 0;
        if (PeerAsn != 0) size += 1 + CodedOutputStream.ComputeUInt32Size(PeerAsn);
        if (Router.Length != 0) size += 1 + CodedOutputStream.ComputeStringSize(Router);
        if (LatencyUs != 0) size += 1 + CodedOutputStream.ComputeUInt32Size(LatencyUs);
        if (Established) size += 1 + 1;
        return size;
    }

    public void WriteTo(CodedOutputStream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (PeerAsn != 0) { output.WriteRawTag(8); output.WriteUInt32(PeerAsn); }
        if (Router.Length != 0) { output.WriteRawTag(18); output.WriteString(Router); }
        if (LatencyUs != 0) { output.WriteRawTag(24); output.WriteUInt32(LatencyUs); }
        if (Established) { output.WriteRawTag(32); output.WriteBool(Established); }
    }

    public void MergeFrom(PbNeighbor message)
    {
        if (message is null) return;
        if (message.PeerAsn != 0) PeerAsn = message.PeerAsn;
        if (message.Router.Length != 0) Router = message.Router;
        if (message.LatencyUs != 0) LatencyUs = message.LatencyUs;
        if (message.Established) Established = message.Established;
    }

    public void MergeFrom(CodedInputStream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            switch (tag)
            {
                case 8: PeerAsn = input.ReadUInt32(); break;
                case 18: Router = input.ReadString(); break;
                case 24: LatencyUs = input.ReadUInt32(); break;
                case 32: Established = input.ReadBool(); break;
                default: input.SkipLastField(); break;
            }
        }
    }
}

public sealed class PbPeerUpdate : IMessage<PbPeerUpdate>
{
    private static readonly FieldCodec<string> TagsCodec = FieldCodec.ForString(58);
    private static readonly FieldCodec<uint> PrefixesCodec = FieldCodec.ForUInt32(66);
    private static readonly FieldCodec<PbNeighbor> NeighborsCodec = FieldCodec.ForMessage(82, PbNeighbor.Parser);

    public static MessageParser<PbPeerUpdate> Parser { get; } = new(() => new PbPeerUpdate());

    public MessageDescriptor Descriptor => throw new NotSupportedException();

    public uint Asn { get; set; }
    public string RouterId { get; set; } = string.Empty;
    public bool Active { get; set; }
    public ulong UptimeSec { get; set; }
    public int RssiDbm { get; set; }
    public double CpuLoad { get; set; }
    public RepeatedField<string> Tags { get; } = new();
    public RepeatedField<uint> Prefixes { get; } = new();
    public PbLocation? Location { get; set; }
    public RepeatedField<PbNeighbor> Neighbors { get; } = new();
    public ulong Sequence { get; set; }

    public PbPeerUpdate Clone()
    {
        var copy = new PbPeerUpdate
        {
            Asn = Asn,
            RouterId = RouterId,
            Active = Active,
            UptimeSec = UptimeSec,
            RssiDbm = RssiDbm,
            CpuLoad = CpuLoad,
            Location = Location?.Clone(),
            Sequence = Sequence,
        };
        copy.Tags.AddRange(Tags);
        copy.Prefixes.AddRange(Prefixes);
        foreach (PbNeighbor n in Neighbors)
        {
            copy.Neighbors.Add(n.Clone());
        }

        return copy;
    }

    public bool Equals(PbPeerUpdate? other) => ReferenceEquals(this, other);

    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    public int CalculateSize()
    {
        int size = 0;
        if (Asn != 0) size += 1 + CodedOutputStream.ComputeUInt32Size(Asn);
        if (RouterId.Length != 0) size += 1 + CodedOutputStream.ComputeStringSize(RouterId);
        if (Active) size += 1 + 1;
        if (UptimeSec != 0) size += 1 + CodedOutputStream.ComputeUInt64Size(UptimeSec);
        if (RssiDbm != 0) size += 1 + CodedOutputStream.ComputeSInt32Size(RssiDbm);
        if (CpuLoad != 0d) size += 1 + 8;
        size += Tags.CalculateSize(TagsCodec);
        size += Prefixes.CalculateSize(PrefixesCodec);
        if (Location is not null) size += 1 + CodedOutputStream.ComputeMessageSize(Location);
        size += Neighbors.CalculateSize(NeighborsCodec);
        if (Sequence != 0) size += 1 + CodedOutputStream.ComputeUInt64Size(Sequence);
        return size;
    }

    public void WriteTo(CodedOutputStream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (Asn != 0) { output.WriteRawTag(8); output.WriteUInt32(Asn); }
        if (RouterId.Length != 0) { output.WriteRawTag(18); output.WriteString(RouterId); }
        if (Active) { output.WriteRawTag(24); output.WriteBool(Active); }
        if (UptimeSec != 0) { output.WriteRawTag(32); output.WriteUInt64(UptimeSec); }
        if (RssiDbm != 0) { output.WriteRawTag(40); output.WriteSInt32(RssiDbm); }
        if (CpuLoad != 0d) { output.WriteRawTag(49); output.WriteDouble(CpuLoad); }
        Tags.WriteTo(output, TagsCodec);
        Prefixes.WriteTo(output, PrefixesCodec);
        if (Location is not null) { output.WriteRawTag(74); output.WriteMessage(Location); }
        Neighbors.WriteTo(output, NeighborsCodec);
        if (Sequence != 0) { output.WriteRawTag(88); output.WriteUInt64(Sequence); }
    }

    public void MergeFrom(PbPeerUpdate message)
    {
        if (message is null) return;
        if (message.Asn != 0) Asn = message.Asn;
        if (message.RouterId.Length != 0) RouterId = message.RouterId;
        if (message.Active) Active = message.Active;
        if (message.UptimeSec != 0) UptimeSec = message.UptimeSec;
        if (message.RssiDbm != 0) RssiDbm = message.RssiDbm;
        if (message.CpuLoad != 0d) CpuLoad = message.CpuLoad;
        Tags.Add(message.Tags);
        Prefixes.Add(message.Prefixes);
        if (message.Location is not null)
        {
            Location ??= new PbLocation();
            Location.MergeFrom(message.Location);
        }

        Neighbors.Add(message.Neighbors);
        if (message.Sequence != 0) Sequence = message.Sequence;
    }

    public void MergeFrom(CodedInputStream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            switch (tag)
            {
                case 8: Asn = input.ReadUInt32(); break;
                case 18: RouterId = input.ReadString(); break;
                case 24: Active = input.ReadBool(); break;
                case 32: UptimeSec = input.ReadUInt64(); break;
                case 40: RssiDbm = input.ReadSInt32(); break;
                case 49: CpuLoad = input.ReadDouble(); break;
                case 58: Tags.AddEntriesFrom(input, TagsCodec); break;
                case 64:
                case 66: Prefixes.AddEntriesFrom(input, PrefixesCodec); break;
                case 74:
                    Location ??= new PbLocation();
                    input.ReadMessage(Location);
                    break;
                case 82: Neighbors.AddEntriesFrom(input, NeighborsCodec); break;
                case 88: Sequence = input.ReadUInt64(); break;
                default: input.SkipLastField(); break;
            }
        }
    }

    public static PbPeerUpdate ParseFrom(byte[] data) => Parser.ParseFrom(data);
}
