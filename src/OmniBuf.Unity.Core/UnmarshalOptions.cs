using System;
using System.Runtime.CompilerServices;

namespace OmniBuf;

/// <summary>
/// Resource limits controlling OmniBuf binary deserialization and structural validation.
/// </summary>
public readonly struct UnmarshalOptions : IEquatable<UnmarshalOptions>
{
    /// <summary>
    /// Default maximum top-level packet byte length (64 MiB).
    /// </summary>
    public const int DefaultMaxMessageBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Default maximum element count for a collection (1,000,000).
    /// </summary>
    public const int DefaultMaxCollectionElements = 1_000_000;

    /// <summary>
    /// Default maximum container nesting depth (<see cref="OmniBufConstants.MaxNestingDepth"/>).
    /// </summary>
    public const int DefaultMaxNestingDepth = OmniBufConstants.MaxNestingDepth;

    private const byte HasMaxMessageBytesMask = 1;
    private const byte HasMaxCollectionElementsMask = 2;
    private const byte HasMaxNestingDepthMask = 4;

    private readonly byte _setMask;
    private readonly int _maxMessageBytes;
    private readonly int _maxCollectionElements;
    private readonly int _maxNestingDepth;

    public UnmarshalOptions(
        int maxMessageBytes = DefaultMaxMessageBytes,
        int maxCollectionElements = DefaultMaxCollectionElements,
        int maxNestingDepth = DefaultMaxNestingDepth)
    {
        if (maxMessageBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessageBytes));
        }

        if (maxCollectionElements < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCollectionElements));
        }

        if (maxNestingDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxNestingDepth));
        }

        _maxMessageBytes = maxMessageBytes;
        _maxCollectionElements = maxCollectionElements;
        _maxNestingDepth = maxNestingDepth;
        _setMask = HasMaxMessageBytesMask | HasMaxCollectionElementsMask | HasMaxNestingDepthMask;
    }

    public int MaxMessageBytes
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_setMask & HasMaxMessageBytesMask) != 0 ? _maxMessageBytes : DefaultMaxMessageBytes;
    }

    public int MaxCollectionElements
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_setMask & HasMaxCollectionElementsMask) != 0 ? _maxCollectionElements : DefaultMaxCollectionElements;
    }

    public int MaxNestingDepth
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_setMask & HasMaxNestingDepthMask) != 0 ? _maxNestingDepth : DefaultMaxNestingDepth;
    }

    public static UnmarshalOptions Default => default;

    public bool Equals(UnmarshalOptions other) =>
        MaxMessageBytes == other.MaxMessageBytes
        && MaxCollectionElements == other.MaxCollectionElements
        && MaxNestingDepth == other.MaxNestingDepth;

    public override bool Equals(object? obj) =>
        obj is UnmarshalOptions other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(MaxMessageBytes, MaxCollectionElements, MaxNestingDepth);

    public static bool operator ==(UnmarshalOptions left, UnmarshalOptions right) =>
        left.Equals(right);

    public static bool operator !=(UnmarshalOptions left, UnmarshalOptions right) =>
        !left.Equals(right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ValidateMessageLength(int length)
    {
        int maxBytes = MaxMessageBytes;
        if (length > maxBytes)
        {
            ThrowMessageLengthExceeded(length, maxBytes);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ValidateCollectionCount(long count)
    {
        int maxElems = MaxCollectionElements;
        if (count > maxElems)
        {
            ThrowCollectionCountExceeded(count, maxElems);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMessageLengthExceeded(int length, int maxBytes) =>
        throw new OmniBufException($"omnibuf: message length {length} exceeds maximum {maxBytes}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCollectionCountExceeded(long count, int maxElems) =>
        throw new OmniBufException($"omnibuf: collection element count {count} exceeds maximum {maxElems}");
}
