namespace AgentTerm.Terminal;

public sealed partial class TerminalSession
{
    /// <summary>Captures an archive without replacing the parser or command ownership of this shell.</summary>
    public byte[] CaptureSnapshot()
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            return _terminal.ExportSnapshot();
        }
    }
}
