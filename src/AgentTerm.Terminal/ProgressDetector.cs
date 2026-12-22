using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentTerm.Terminal;

public sealed record InferredProgress(string Message, int? Percent, DateTimeOffset? ExpiresAt);

public readonly record struct TerminalActivity(IReadOnlyList<ProgramStatus> Reports, string Title, InferredProgress? Inferred, bool Executing);

internal sealed partial class ProgressDetector
{
    private enum Indicator { Percent, Count, Bar, Spinner }
    private readonly record struct Pattern(string Label, Indicator Kind, int Total);
    private readonly record struct Observation(Pattern Pattern, decimal Value, string Line);
    private readonly record struct Candidate(long Row, decimal Value, decimal First, int Changes, DateTimeOffset Changed, bool Confirmed);

    private const int MaxSlicesPerRead = 24;
    private int _slicesLeft = MaxSlicesPerRead;
    private Dictionary<Pattern, Candidate> _previous = new(), _current = new();
    private long _minimumRow;
    private long _version = -1;
    private long _progressReportVersion;
    private bool _command;
    private InferredProgress? _progress;

    internal void ClearEvidence()
    {
        _progress = null;
        _previous.Clear();
        _current.Clear();
    }

    internal void Reset()
    {
        ClearEvidence();
        _command = false;
        _minimumRow = 0;
    }

    internal void Prompt(TerminalSemanticPrompt prompt, GhosttyTerminal terminal)
    {
        if (prompt.Step == SemanticPromptStep.PromptStart && !prompt.StartsNewPrompt) return;
        Reset();
        _command = prompt.Step == SemanticPromptStep.OutputStart;
        if (!_command) _minimumRow = terminal.ActiveTop + terminal.ReadActiveCursorRow() + 1;
    }

    internal int? FindRedraw(ReadOnlySpan<byte> bytes)
    {
        if (_slicesLeft == 0) return null;
        _slicesLeft--;
        var offset = 0;
        while (offset < bytes.Length)
        {
            var cr = bytes[offset..].IndexOf((byte)'\r');
            if (cr < 0) break;
            offset += cr + 1;
            if (offset < bytes.Length && bytes[offset] == '\n') continue;
            return offset;
        }
        return null;
    }

    internal InferredProgress? Read(GhosttyTerminal terminal, DateTimeOffset now, bool executing = false)
    {
        Sample(terminal, now, executing);
        _slicesLeft = MaxSlicesPerRead;
        return _progress;
    }

    internal void Sample(GhosttyTerminal terminal, DateTimeOffset now, bool executing)
    {
        if (_progressReportVersion != terminal.ProgressReportVersion)
        {
            ClearEvidence();
            _progressReportVersion = terminal.ProgressReportVersion;
        }
        if (_progress?.ExpiresAt <= now) _progress = null;
        if (_version == terminal.ContentVersion) return;
        _version = terminal.ContentVersion;
        try
        {
            var (first, text) = terminal.ReadProgressRows(_minimumRow);
            var row = first;
            _current.Clear();
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                if (line.Length is > 0 and <= 512 && Parse(line.Trim()) is { } next)
                    Observe(next, row, first, now, _command || executing);
                row++;
            }
            (_previous, _current) = (_current, _previous);
        }
        catch (InvalidOperationException error)
        {
            System.Diagnostics.Trace.TraceWarning("Could not sample taskbar progress: {0}", error.Message);
        }
    }

    private void Observe(Observation next, long row, long first, DateTimeOffset now, bool integrated)
    {
        var (pattern, value, line) = next;
        var spinner = pattern.Kind == Indicator.Spinner;
        if (_current.ContainsKey(pattern) || !_previous.TryGetValue(pattern, out var prior) ||
            prior.Row < first || (!spinner && value < prior.Value) ||
            (!integrated && now - prior.Changed >= TimeSpan.FromMinutes(1)))
        {
            _current[pattern] = new(row, value, value, 0, now, false);
            return;
        }
        if (value == prior.Value)
        {
            _current[pattern] = prior with { Row = row };
            return;
        }

        var changes = prior.Changes + 1;
        var confirmed = prior.Confirmed || changes >= 2 && (!spinner || value == prior.First);
        _current[pattern] = new(row, value, prior.First, changes, now, confirmed);
        if (confirmed)
            _progress = new(line, spinner ? null : (int)(100 * value / pattern.Total), integrated ? null : now.AddMinutes(1));
    }

    [GeneratedRegex(@"(?<![\w./-])(?<percent>[0-9]{1,3}(?:\.[0-9]{1,3})?) *%|(?<![\w./-])(?<count>[0-9]{1,9})(?: */ *| +of +)(?<total>[0-9]{1,9})(?![\w./-])")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"\[(?<fill>[#=>█▓━]+)[ .\-░▒─]*\]|(?<fill>[█▓━]+)[░▒─]*")]
    private static partial Regex Bar();

    private static Observation? Parse(ReadOnlySpan<char> text)
    {
        const string frames = @"|/-\⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";
        if (text.IsEmpty || text.Contains("$ ", StringComparison.Ordinal) || text.StartsWith("PS ", StringComparison.Ordinal) ||
            (text.Contains("> ", StringComparison.Ordinal) && !text.Contains('['))) return null;
        if (!text.ContainsAny("%/[█▓━") && !text.Contains(" of ", StringComparison.Ordinal) &&
            !frames.Contains(text[0]) && !frames.Contains(text[^1])) return null;
        var line = text.ToString();
        var numeric = Numeric().Match(line);
        var bar = Bar().Match(line);
        if (numeric.Success)
        {
            var label = line[..(bar.Success ? Math.Min(bar.Index, numeric.Index) : numeric.Index)].TrimEnd();
            if (numeric.Groups["percent"] is { Success: true } percent)
            {
                var value = decimal.Parse(percent.ValueSpan, CultureInfo.InvariantCulture);
                return value <= 100 ? new(new(label, Indicator.Percent, 100), value, line) : null;
            }
            var count = int.Parse(numeric.Groups["count"].ValueSpan, CultureInfo.InvariantCulture);
            var total = int.Parse(numeric.Groups["total"].ValueSpan, CultureInfo.InvariantCulture);
            return total > 0 && count <= total ? new(new(label, Indicator.Count, total), count, line) : null;
        }
        if (bar.Success)
        {
            var total = bar.Length - (line[bar.Index] == '[' ? 2 : 0);
            return total >= 5 ? new(new(line[..bar.Index], Indicator.Bar, total), bar.Groups["fill"].Length, line) : null;
        }
        if (frames.Contains(line[0]) && (line.Length == 1 || line[1] == ' '))
            return new(new(line[1..], Indicator.Spinner, 0), line[0], line);
        if (frames.Contains(line[^1]) && line[^2] == ' ')
            return new(new(line[..^1], Indicator.Spinner, 0), line[^1], line);
        return null;
    }
}
