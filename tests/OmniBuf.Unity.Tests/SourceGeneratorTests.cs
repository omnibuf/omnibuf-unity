using System.Diagnostics.CodeAnalysis;
using OmniBuf;
using OmniBuf.Unity.Conformance;
using OmniBuf.Unity.Math;
using Xunit;

namespace OmniBuf.Unity.Tests;

public enum EntityState
{
    Idle = 0,
    Moving = 1,
    Attacking = 2,
}

[OmniBufMessage(TypeName = "PlayerTransform")]
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Exercises Unity struct field source generation.")]
public partial struct PlayerTransform
{
    [OmniBufField(1, Name = "entity_id")]
    public uint EntityId;

    [OmniBufField(2, Name = "position")]
    public Vector3 Position;

    [OmniBufField(3, Name = "rotation")]
    public Quaternion Rotation;

    [OmniBufField(4, Name = "tint")]
    public Color32 Tint;

    [OmniBufField(5, Name = "state")]
    public EntityState State;

    [OmniBufField(6, Name = "health", OmitEmpty = true)]
    public float Health;
}

[OmniBufMessage(TypeName = "SceneChunk", GenerateOpaque = true)]
public sealed partial class SceneChunk
{
    [OmniBufField(1, Name = "chunk_id")]
    public ulong ChunkId { get; set; }

    [OmniBufField(2, Name = "name")]
    public string Name { get; set; } = string.Empty;

    [OmniBufField(3, Name = "bounds")]
    public Bounds ChunkBounds { get; set; }

    [OmniBufField(4, Name = "viewport")]
    public Rect Viewport { get; set; }

    [OmniBufField(5, Name = "players")]
    public List<PlayerTransform> Players { get; set; } = new();

    [OmniBufField(6, Name = "waypoints")]
    public Vector2[] Waypoints { get; set; } = Array.Empty<Vector2>();

    [OmniBufField(7, Name = "scores")]
    public Dictionary<string, ulong> Scores { get; set; } = new();

    [OmniBufField(8, Name = "optional_seed")]
    public int? OptionalSeed { get; set; }
}

public sealed class SourceGeneratorTests
{
    [Fact]
    public void PartialStruct_WithUnityMathFields_RoundTripsAndSelfDescribes()
    {
        var original = new PlayerTransform
        {
            EntityId = 77u,
            Position = new Vector3(1.5f, -2.25f, 10.75f),
            Rotation = new Quaternion(0f, 0.70710677f, 0f, 0.70710677f),
            Tint = new Color32(255, 128, 64, 255),
            State = EntityState.Attacking,
            Health = -0.0f, // negative zero must be preserved even with OmitEmpty = true
        };

        byte[] wire = PlayerTransform.MarshalOmniBuf(original, new MarshalOptions(selfDescribing: true));
        PlayerTransform decoded = PlayerTransform.UnmarshalOmniBuf(wire);

        Assert.Equal(original.EntityId, decoded.EntityId);
        Assert.Equal(original.Position, decoded.Position);
        Assert.Equal(original.Rotation, decoded.Rotation);
        Assert.Equal(original.Tint, decoded.Tint);
        Assert.Equal(original.State, decoded.State);
        Assert.Equal(BitConverter.SingleToInt32Bits(-0.0f), BitConverter.SingleToInt32Bits(decoded.Health));

        SchemaMeta? meta = SchemaMeta.ReadField0(wire);
        Assert.NotNull(meta);
        Assert.Equal("PlayerTransform", meta!.TypeName);
        Assert.Equal("position", meta.Fields[2]);
        Assert.True(meta.Children.ContainsKey(2));
        Assert.Equal("x", meta.Children[2].Fields[1]);

        Dictionary<string, object?> blind = OmniBufBlind.DecodeBlind(wire);
        Assert.Equal(77UL, blind["entity_id"]);
        var posMap = Assert.IsType<Dictionary<string, object?>>(blind["position"]);
        Assert.Equal(1.5f, posMap["x"]);
    }

    [Fact]
    public void PartialStruct_InPlaceRefUnmarshal_ClearsStaleFields()
    {
        var target = new PlayerTransform
        {
            EntityId = 999u,
            Position = new Vector3(9f, 9f, 9f),
            State = EntityState.Moving,
            Health = 100f,
        };

        PlayerTransform.UnmarshalOmniBuf(ReadOnlySpan<byte>.Empty, ref target);

        Assert.Equal(0u, target.EntityId);
        Assert.Equal(default, target.Position);
        Assert.Equal(EntityState.Idle, target.State);
        Assert.Equal(0f, target.Health);
    }

    [Fact]
    public void PartialClass_NestedStructsArraysMapsAndOpaqueView_WorkEndToEnd()
    {
        var chunk = new SceneChunk
        {
            ChunkId = 42UL,
            Name = "forest-01",
            ChunkBounds = new Bounds(new Vector3(0f, 5f, 0f), new Vector3(100f, 20f, 100f)),
            Viewport = new Rect(0f, 0f, 1920f, 1080f),
            Players = new List<PlayerTransform>
            {
                new()
                {
                    EntityId = 1u,
                    Position = new Vector3(1f, 2f, 3f),
                    Rotation = new Quaternion(0f, 0f, 0f, 1f),
                    Tint = new Color32(10, 20, 30, 255),
                    State = EntityState.Moving,
                    Health = 88.5f,
                },
            },
            Waypoints = [new Vector2(10f, 20f), new Vector2(-5.5f, 42.25f)],
            Scores = new Dictionary<string, ulong>
            {
                ["🚀_astral_1f680"] = 200UL,
                ["！_fullwidth_ff01"] = 100UL,
            },
            OptionalSeed = -12345,
        };

        byte[] wire = chunk.MarshalOmniBuf(new MarshalOptions(selfDescribing: true, deterministic: true));
        SceneChunk decoded = SceneChunk.UnmarshalOmniBuf(wire);

        Assert.Equal(42UL, decoded.ChunkId);
        Assert.Equal("forest-01", decoded.Name);
        Assert.Equal(chunk.ChunkBounds, decoded.ChunkBounds);
        Assert.Equal(chunk.Viewport, decoded.Viewport);
        Assert.Single(decoded.Players);
        Assert.Equal(1u, decoded.Players[0].EntityId);
        Assert.Equal(2, decoded.Waypoints.Length);
        Assert.Equal(new Vector2(-5.5f, 42.25f), decoded.Waypoints[1]);
        Assert.Equal(100UL, decoded.Scores["！_fullwidth_ff01"]);
        Assert.Equal(200UL, decoded.Scores["🚀_astral_1f680"]);
        Assert.Equal(-12345, decoded.OptionalSeed);

        // Verify deterministic UTF-8 key sort order in blind JSON
        string json = OmniBufBlind.DecodeBlindJson(wire);
        int idxFf01 = json.IndexOf("！_fullwidth_ff01", StringComparison.Ordinal);
        int idxRocket = json.IndexOf("🚀_astral_1f680", StringComparison.Ordinal);
        Assert.True(idxFf01 >= 0 && idxRocket > idxFf01);

        // Verify source-generated Opaque view
        var opaque = new OpaqueSceneChunk(wire);
        Assert.Equal(42UL, opaque.ChunkId);
        Assert.Equal("forest-01", opaque.Name);

        opaque.Name = "forest-02-expanded";
        opaque.ChunkId = 99UL;
        Assert.True(opaque.TryMarshal(out byte[] spliced, out string? err));
        Assert.Null(err);

        SceneChunk afterSplice = SceneChunk.UnmarshalOmniBuf(spliced);
        Assert.Equal(99UL, afterSplice.ChunkId);
        Assert.Equal("forest-02-expanded", afterSplice.Name);
        Assert.Single(afterSplice.Players);
    }

    [Fact]
    public void CyclicTreeNode_SelfDescribing_RespectsMaxNestingDepth()
    {
        UnityTreeNode root = new() { Id = 1u, Name = "node-1" };
        UnityTreeNode cur = root;
        for (uint i = 2; i <= 18; i++)
        {
            cur.Primary = new UnityTreeNode { Id = i, Name = $"node-{i}" };
            cur = cur.Primary;
        }

        byte[] wire = UnityTreeNode.MarshalOmniBuf(root, new MarshalOptions(selfDescribing: true));
        OmniBufDecoder.ValidateMessage(wire);

        UnityTreeNode round = UnityTreeNode.UnmarshalOmniBuf(wire);
        Assert.Equal("node-1", round.Name);
        Assert.Equal("node-2", round.Primary!.Name);

        Dictionary<string, object?> blind = OmniBufBlind.DecodeBlind(wire);
        Assert.Equal("node-1", blind["name"]);
        var child = Assert.IsType<Dictionary<string, object?>>(blind["primary"]);
        Assert.Equal("node-2", child["name"]);
    }
}
