namespace StatMaster.Protocol;

/// <summary>
/// Jedna ramka protokołu: typ wiadomości + surowy payload.
/// </summary>

public class ProtocolFrame //frame model class
{
    public ProtocolFrame(MessageType type, byte[] payload) //constructor to store the type and payload
    { 
        Type = type; //assign the type
        Payload = payload ?? Array.Empty<byte>(); 
    }

    public MessageType Type { get; } 
    public byte[] Payload { get; } 
}
//Responsibility of file: in-memory model of one protocol frame.