using AgentTerm.Agents;
using AgentTerm.Terminal;

namespace AgentTerm_App;

public sealed partial class MainPage
{
    private volatile PanePreview? _preview;
    private AgentTask? _previewTask;
    private (AgentState State, int Requests, bool Active) _previewAgent;
    private int _previewPending;
    private bool _readingPreview;

    internal event Action? PreviewChanged;
    internal PreviewRow? ReadPreview(int tab, int pane, DateTimeOffset now)
    {
        var agent = AgentProgramStatus;
        if (agent is not null && _agent.Request is QuestionRequest question)
            agent = agent with { Message = question.Question };
        return _preview?.Read(tab, pane, agent, now);
    }

    private void SetPreviewEnabled(bool enabled)
    {
        if (enabled == (_preview is not null)) return;
        _preview = enabled ? new(Profile.Name, DateTimeOffset.UtcNow) : null;
        _previewAgent = default;
        _previewTask = null;
        if (!enabled) return;
        PreviewAgentChanged();
        PreviewProgressChanged();
    }

    private void PreviewAgentChanged()
    {
        var state = (_agent.State, _agent.RequestRevision, _agent.HasActiveTurn);
        if (_preview is null || state == _previewAgent) return;
        _previewAgent = state;
        var task = _agent.RunningTask;
        _preview.UpdateAgent(_previewTask?.Title ?? "", task is null ? _previewTask?.LastOutcome : null, DateTimeOffset.UtcNow);
        _previewTask = task;
        PreviewChanged?.Invoke();
    }

    private void PreviewProgressChanged()
    {
        if (_preview?.UpdateProgress(_effects?.Progress) == true) PreviewChanged?.Invoke();
    }

    private void ResetSessionPreview()
    {
        if (_preview is null) return;
        _preview = new(Profile.Name, DateTimeOffset.UtcNow);
        PreviewChanged?.Invoke();
    }

    private void RequestPreviewRead()
    {
        if (_preview is null || Interlocked.Exchange(ref _previewPending, 1) != 0) return;
        if (!_dispatcher.TryEnqueue(ReadPreviewAsync)) Volatile.Write(ref _previewPending, 0);
    }

    private async void ReadPreviewAsync()
    {
        if (_readingPreview) return;
        _readingPreview = true;
        try
        {
            while (Volatile.Read(ref _previewPending) != 0)
            {
                await Task.Delay(150);
                Volatile.Write(ref _previewPending, 0);
                if (_preview is not { } preview || _session is not { } session) return;
                var infer = TerminalPreferences.Current.Effects.Progress && _effects?.HasProgress != true && !AgentBusy;
                try
                {
                    var signals = await session.DispatchAsync(owner => owner.ReadActivity(infer));
                    if (preview == _preview && preview.UpdateTerminal(signals)) PreviewChanged?.Invoke();
                }
                catch (TerminalOperationQueueFullException) { Volatile.Write(ref _previewPending, 1); }
                catch (ObjectDisposedException) when (session != _session) { }
            }
        }
        finally { _readingPreview = false; }
    }
}
