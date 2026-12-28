#if UNITY_5_3_OR_NEWER
using System;
using OmniBuf;
using UnityEngine;

namespace OmniBuf.Unity
{
    /// <summary>
    /// Unity ScriptableObject storing an imported .obuf binary packet.
    /// </summary>
    public sealed class OmniBufAsset : ScriptableObject
    {
        [SerializeField]
        [HideInInspector]
        private byte[] _bytes = Array.Empty<byte>();

        public byte[] Bytes => _bytes ?? Array.Empty<byte>();

        public ReadOnlySpan<byte> Span => Bytes.AsSpan();

        public int ByteLength => Bytes.Length;

        public void SetBytes(byte[] bytes)
        {
            _bytes = bytes ?? Array.Empty<byte>();
        }

        public SchemaMeta ReadSchemaMeta()
        {
            return SchemaMeta.ReadField0(Span);
        }

        public string DecodeBlindJson(bool fallbackOnNonFinite = true)
        {
            return OmniBufBlind.DecodeBlindJson(Span, fallbackOnNonFinite: fallbackOnNonFinite);
        }
    }
}
#endif
