using System.Buffers.Binary;
using OmniBuf;

namespace OmniBuf.Unity.Conformance;

public static class Program
{
    private const uint MaxFrameBytes = 16 * 1024 * 1024;
    private const uint WireFormatJson = 2;

    private const uint TierAnnotatedStruct = 3;
    private const uint TierBlind = 4;

    public static int Main()
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        Span<byte> lenBuf = stackalloc byte[4];

        while (true)
        {
            int headerRead = ReadExactOrEof(stdin, lenBuf);
            if (headerRead == 0)
            {
                return 0;
            }

            if (headerRead < 4)
            {
                Console.Error.WriteLine("conformance-unity: truncated 4-byte frame length header");
                return 1;
            }

            uint frameLen = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf);
            if (frameLen > MaxFrameBytes)
            {
                Console.Error.WriteLine($"conformance-unity: frame size {frameLen} exceeds maximum {MaxFrameBytes}");
                return 1;
            }

            var reqBytes = new byte[frameLen];
            if (frameLen > 0)
            {
                int bodyRead = ReadExactOrEof(stdin, reqBytes);
                if (bodyRead < (int)frameLen)
                {
                    Console.Error.WriteLine("conformance-unity: unexpected EOF reading request body");
                    return 1;
                }
            }

            ConformanceRequestFrame req = ConformanceRequestFrame.UnmarshalOmniBuf(reqBytes);
            ConformanceResponseFrame resp = HandleRequest(req);
            byte[] respBytes = ConformanceResponseFrame.MarshalOmniBuf(resp);

            BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)respBytes.Length);
            stdout.Write(lenBuf);
            if (respBytes.Length > 0)
            {
                stdout.Write(respBytes, 0, respBytes.Length);
            }

            stdout.Flush();
        }
    }

    private static int ReadExactOrEof(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer.Slice(total));
            if (n == 0)
            {
                return total;
            }

            total += n;
        }

        return total;
    }

    public static ConformanceResponseFrame HandleRequest(ConformanceRequestFrame req)
    {
        ArgumentNullException.ThrowIfNull(req);

        try
        {
            return req.Tier switch
            {
                TierBlind => HandleBlindTier(req),
                TierAnnotatedStruct => HandleAnnotatedStructTier(req),
                _ => new ConformanceResponseFrame { Skipped = $"tier {req.Tier} not enabled for Unity runtime" },
            };
        }
        catch (OmniBufException ex)
        {
            return new ConformanceResponseFrame { ParseError = ex.Message };
        }
        catch (Exception ex)
        {
            return new ConformanceResponseFrame { RuntimeError = ex.Message };
        }
    }

    private static ConformanceResponseFrame HandleBlindTier(ConformanceRequestFrame req)
    {
        try
        {
            if (req.RequestedOutputFormat == WireFormatJson)
            {
                string json = OmniBufBlind.DecodeBlindJson(req.OmniBufPayload, fallbackOnNonFinite: true);
                return new ConformanceResponseFrame { JsonPayload = json };
            }

            _ = OmniBufBlind.DecodeBlind(req.OmniBufPayload);
            return new ConformanceResponseFrame();
        }
        catch (OmniBufException ex)
        {
            return new ConformanceResponseFrame { ParseError = ex.Message };
        }
    }

    private static ConformanceResponseFrame HandleAnnotatedStructTier(ConformanceRequestFrame req)
    {
        var opts = new MarshalOptions(selfDescribing: req.SelfDescribing, deterministic: true);
        switch (req.MessageType)
        {
            case "omnibuf.bench.PeerUpdate":
                {
                    var msg = new UnityPeerUpdate
                    {
                        Asn = 999u,
                        RouterId = "stale",
                        Active = true,
                        Tags = new List<string> { "stale" },
                        Location = new UnityLocation { City = "stale" },
                    };
                    try { UnityPeerUpdate.UnmarshalOmniBuf(req.OmniBufPayload, msg); }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { ParseError = ex.Message }; }
                    try { return new ConformanceResponseFrame { OmniBufPayload = UnityPeerUpdate.MarshalOmniBuf(msg, opts) }; }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { SerializeError = ex.Message }; }
                }

            case "omnibuf.conformance.TreeNode":
                {
                    UnityTreeNode msg;
                    try { msg = UnityTreeNode.UnmarshalOmniBuf(req.OmniBufPayload); }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { ParseError = ex.Message }; }
                    try { return new ConformanceResponseFrame { OmniBufPayload = UnityTreeNode.MarshalOmniBuf(msg, opts) }; }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { SerializeError = ex.Message }; }
                }

            case "omnibuf.conformance.NestedCluster":
                {
                    UnityNestedCluster msg;
                    try { msg = UnityNestedCluster.UnmarshalOmniBuf(req.OmniBufPayload); }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { ParseError = ex.Message }; }
                    try { return new ConformanceResponseFrame { OmniBufPayload = UnityNestedCluster.MarshalOmniBuf(msg, opts) }; }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { SerializeError = ex.Message }; }
                }

            case "omnibuf.conformance.TestAllTypes":
                {
                    var msg = new UnityTestAllTypes
                    {
                        F1Uint32 = 999u,
                        F5Bool = true,
                        F6String = "stale",
                        F8SubMsg = new UnityAllTypesSubMsg { Id = 999u, Label = "stale", Flag = true, Score = -1L },
                        F9StringArr = new List<string> { "stale" },
                        F12MapStrUint = new Dictionary<string, ulong> { ["stale"] = 999UL },
                    };
                    try { UnityTestAllTypes.UnmarshalOmniBuf(req.OmniBufPayload, msg); }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { ParseError = ex.Message }; }
                    try { return new ConformanceResponseFrame { OmniBufPayload = UnityTestAllTypes.MarshalOmniBuf(msg, opts) }; }
                    catch (OmniBufException ex) { return new ConformanceResponseFrame { SerializeError = ex.Message }; }
                }

            default:
                return new ConformanceResponseFrame { Skipped = $"unsupported annotated struct type: {req.MessageType}" };
        }
    }
}
