namespace AgentTerm.Terminal;

public sealed partial class TerminalSession
{
    private void DrainHostResponses()
    {
        foreach (var reply in _terminal.TakeResponses())
            if (_disposeTask is null && _stopTask is null) _connection.SendReply(reply);
    }

    public void SetHostCapabilities(TerminalHostCapabilities capabilities)
    {
        using (_gate.Enter())
        {
            ThrowIfClosed();
            _terminal.SetHostCapabilities(capabilities);
            DrainHostResponses();
        }
    }

    public string ReadDiagnosticReport()
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            return _terminal.ReadDiagnosticReport();
        }
    }

    public bool UnknownSequenceDiagnosticsEnabled { get { using (_gate.Enter()) return _terminal.UnknownSequenceDiagnosticsEnabled; } }

    public void SetUnknownSequenceDiagnostics(bool enabled)
    {
        using (_gate.Enter())
        {
            ThrowIfClosed();
            _terminal.SetUnknownSequenceDiagnostics(enabled);
        }
    }
}
