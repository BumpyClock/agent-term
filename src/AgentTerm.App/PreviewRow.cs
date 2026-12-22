using AgentTerm.Agents;
using AgentTerm.Terminal;

namespace AgentTerm_App;

internal enum PreviewState { Blocked, Error, Paused, Working, Done, Stopped }

internal sealed record PreviewRow(int Tab, int Pane, PreviewState State, string Name, string Detail, int? Percent, DateTimeOffset? ExpiresAt)
{
    internal string Status { get; init; } = State.ToString();
}

internal sealed class PanePreview(string shell, DateTimeOffset enabledAt)
{
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromSeconds(10);
    private sealed record Result(PreviewState State, string Name, string Detail, DateTimeOffset Reported, string? ReportId = null);
    private DateTimeOffset _lastReport = enabledAt;
    private Result? _result;
    private TerminalActivity _signals = new([], "", null, false);
    private (TerminalProgressState State, int Percent)? _progress;
    private readonly ProgramTitle.Cache _title = new();

    internal bool UpdateTerminal(TerminalActivity signals)
    {
        if (_signals == signals) return false;
        if ((signals.Executing && !_signals.Executing) || (signals.Inferred is not null && signals.Inferred != _signals.Inferred))
            _result = null;
        if (!ReferenceEquals(signals.Reports, _signals.Reports))
        {
            if (_result?.ReportId is { } id && !signals.Reports.Any(report => report.Id == id)) _result = null;
            RecordLatestResult(signals.Reports.MaxBy(status => status.UpdatedAt), signals.Executing);
        }
        _signals = signals;
        return true;
    }

    private void RecordLatestResult(ProgramStatus? latest, bool executing)
    {
        if (latest is null || latest.UpdatedAt <= _lastReport) return;
        _lastReport = latest.UpdatedAt;
        _result = null;
        if (!latest.IsActive && executing || latest.State is not (ProgramState.Done or ProgramState.Error)) return;
        var state = latest.State == ProgramState.Done ? PreviewState.Done : PreviewState.Error;
        _result = new(state, ProgramStatusPresentation.Name(latest), Detail(latest), latest.UpdatedAt, latest.Id);
    }

    internal bool UpdateProgress((TerminalProgressState State, int Percent)? progress)
    {
        if (_progress == progress) return false;
        _progress = progress;
        if (progress is not null) _result = null;
        return true;
    }

    internal void UpdateAgent(string title, WorkStatus? outcome, DateTimeOffset now)
    {
        _lastReport = now;
        _result = outcome switch
        {
            WorkStatus.Succeeded => new(PreviewState.Done, title, "", now),
            WorkStatus.Failed => new(PreviewState.Error, title, "", now),
            WorkStatus.Cancelled => new(PreviewState.Stopped, title, "", now),
            _ => null
        };
    }

    internal PreviewRow? Read(int tab, int pane, ProgramStatus? agent, DateTimeOffset now)
    {
        var reports = _signals.Reports.Where(status => status.State is ProgramState.Working or ProgramState.Blocked ||
            status.State == ProgramState.Error && status.UpdatedAt + ResultLifetime > now);
        if (agent is not null) reports = reports.Append(agent);
        if (ProgramStatusPresentation.ActivePrimary(reports) is { } primary)
        {
            var state = primary.State switch
            {
                ProgramState.Blocked => PreviewState.Blocked,
                ProgramState.Error => PreviewState.Error,
                _ => PreviewState.Working
            };
            return new(tab, pane, state, ProgramStatusPresentation.Name(primary), Detail(primary), primary.Progress,
                state == PreviewState.Error ? primary.UpdatedAt + ResultLifetime : null)
            {
                Status = ProgramStatusPresentation.StateLabel(primary)
            };
        }

        var name = _title.Read(_signals.Title) ?? shell;
        if (_progress is { } progress)
        {
            var state = progress.State switch
            {
                TerminalProgressState.Pause => PreviewState.Paused,
                TerminalProgressState.Error => PreviewState.Error,
                _ => PreviewState.Working
            };
            return new(tab, pane, state, name, "", progress.State == TerminalProgressState.Indeterminate ? null : progress.Percent, null);
        }
        if (_result is { } result && result.Reported + ResultLifetime > now)
            return new(tab, pane, result.State, result.Name, result.Detail, null, result.Reported + ResultLifetime);
        if (_signals.Inferred is { } inferred && (inferred.ExpiresAt is null || inferred.ExpiresAt > now))
            return new(tab, pane, PreviewState.Working, name, inferred.Message, inferred.Percent, inferred.ExpiresAt);
        return null;
    }

    private static string Detail(ProgramStatus status) => ProgramStatusPresentation.Clean(status.Message ?? "");
}
