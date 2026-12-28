namespace OmniBuf;

/// <summary>
/// Implemented by source-generated OmniBuf message types.
/// </summary>
public interface IOmniBufMessage
{
    byte[] MarshalOmniBuf(MarshalOptions options = default);

    void MarshalOmniBuf(OmniBufEncoder encoder, MarshalOptions options = default);
}
