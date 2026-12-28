using System;

namespace OmniBuf;

/// <summary>
/// Options controlling OmniBuf binary serialization.
/// </summary>
public readonly struct MarshalOptions : IEquatable<MarshalOptions>
{
    private readonly bool _nonDeterministic;

    public MarshalOptions(bool selfDescribing = false, bool deterministic = true)
    {
        SelfDescribing = selfDescribing;
        _nonDeterministic = !deterministic;
    }

    public bool SelfDescribing { get; }

    public bool Deterministic => !_nonDeterministic;

    public static MarshalOptions Default => default;

    public bool Equals(MarshalOptions other) =>
        SelfDescribing == other.SelfDescribing
        && Deterministic == other.Deterministic;

    public override bool Equals(object? obj) =>
        obj is MarshalOptions other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(SelfDescribing, Deterministic);

    public static bool operator ==(MarshalOptions left, MarshalOptions right) =>
        left.Equals(right);

    public static bool operator !=(MarshalOptions left, MarshalOptions right) =>
        !left.Equals(right);
}
