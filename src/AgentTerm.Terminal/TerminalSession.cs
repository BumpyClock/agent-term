using System.Diagnostics;
using System.Text;
using AgentTerm.Agents;

namespace AgentTerm.Terminal;

/// <summary>Owns one shell and serializes access to its Ghostty terminal state.</summary>
public sealed partial class TerminalSession : IAsyncDisposable, IHostTerminal
{
    private readonly object _renderGate = new();
    private readonly TerminalGate _gate = new();
    private readonly GhosttyTerminal _terminal;
    private readonly ConPtyConnection _connection;
    private readonly Task<int> _completion;
    private readonly ShellProfile _profile;
    private readonly string _promptToken = Guid.NewGuid().ToString("N");
    private readonly string _commandPath = Path.Combine(Path.GetTempPath(), "agent-term-" + Guid.NewGuid().ToString("N") + ".input");
    private FileStream? _commandMailbox;
    private readonly ShellPromptProtocol _prompt;
    private readonly ProgramStatusProtocol _programStatus = new();
    private readonly ProgressDetector _progress = new();
    private sealed class OwnedCommand
    {
        public readonly string Id = "a:" + Guid.NewGuid().ToString("N")[..8];
        public readonly CommandOutputCapture Capture;
        public OwnedCommand() { Capture = new(Id); }
        public readonly TaskCompletionSource<TerminalExecutionResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Interrupted;
        public bool InteractiveInput;
    }
    private OwnedCommand? _owned;
    private bool InputBlocked => _owned is { InteractiveInput: false } || ReservationPending || _restoringDraft;
    public bool AgentOwnsTerminal { get { using (_gate.Enter()) return _owned is not null || ReservationPending || _restoringDraft; } }
    public void AllowAgentInteractiveInput() { using (_gate.Enter()) { if (_owned is not null) _owned.InteractiveInput = true; } }
    private bool _started;
    private Task? _stopTask;
    private Task? _disposeTask;

    private void ThrowIfClosed() => ObjectDisposedException.ThrowIf(_disposeTask is not null, this);

    public TerminalSession(ushort columns = 80, ushort rows = 24, ShellProfile? profile = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ConPTY requires Windows.");
        _profile = profile ?? ShellProfile.Default;
        _prompt = new(_promptToken);
        if (ShellIntegration.SupportsIntegration(_profile)) _prompt.State = ShellPromptState.Initializing;
        _prompt.Marker += message => { if (_restoringDraft && message == "restored;" + _mailboxPending) _draftRestored = true; };
        _prompt.Marker += ReanchorMarker;
        _prompt.Marker += MailboxMarker;
        _prompt.PromptStarted += _programStatus.EndCommand;
        _prompt.PromptStarted += _progress.Reset;
        _prompt.PromptStarted += ClearTitle;
        _columns = columns;
        _connection = new ConPtyConnection(columns, rows);
        _terminal = new GhosttyTerminal(columns, rows);
        _terminal.ConfigureConPtyHost();
        _stream = ConfigureProtocol();
        ConfigureImages();
        _connection.OutputReceived += ProcessOutput;
        _completion = CompleteAsync();
    }

    public void SetBottomAnchored(bool anchored) => MutateView(() => _terminal.SetBottomAnchored(anchored));
    public bool AgentEntryAvailable { get { using (_gate.Enter()) return _prompt.AgentEntryAvailable; } }

    public string ShellName => _profile.Name;
    public ShellProfile Profile => _profile;
    public Task<int> Completion => _completion;
    public int ProcessId => _connection.ProcessId;
    /// <summary>Raised on a background thread when output or search highlights are ready. Handlers must return promptly.</summary>
    public event Action? OutputAvailable;

    public TerminalActivity ReadActivity(bool infer)
    {
        using (_gate.Enter())
        {
            var reports = _programStatus.ReadStatuses();
            var executing = _prompt.State == ShellPromptState.Executing || _mailboxPending is not null;
            var sample = infer && _disposeTask is null && !_connection.Completion.IsCompleted &&
                _prompt.State != ShellPromptState.Ready && !reports.Any(report => report.IsActive && report.State != ProgramState.Idle);
            return new(reports, _title, sample ? _progress.Read(_terminal, DateTimeOffset.UtcNow, executing) : null, executing);
        }
    }

    /// <summary>Remaining synchronized-output hold delay after ReadFrame, or null when no recapture is required.</summary>
    public TimeSpan? PendingFrameRefreshDelay { get { using (_gate.Enter()) return _disposeTask is null ? _terminal.PendingFrameRefreshDelay : null; } }

    public IReadOnlyList<ProgramStatus> ReadProgramStatuses()
    {
        using (_gate.Enter()) return _programStatus.ReadStatuses();
    }

    private string _title = "";

    /// <summary>The title a program set with OSC 0 or OSC 2 since the last integrated prompt, or empty.</summary>
    public string Title { get { using (_gate.Enter()) return _title; } }

    private void ClearTitle() => _title = "";

    private async Task<int> CompleteAsync()
    {
        try { return await _connection.Completion.ConfigureAwait(false); }
        finally
        {
            using (_gate.Enter())
            {
                _programStatus.EndCommand();
                _progress.Reset();
            }
            EndEffects();
        }
    }

    public void Start() => Start(null);

    public void Start(ShellDirectory? directory)
    {
        var launch = _profile.ForSplit(directory);
        using (_gate.Enter())
        {
            ThrowIfClosed();
            if (_started) throw new InvalidOperationException("This session has already started.");
            // The shell starts here, so report it before the first prompt does.
            if (launch != _profile) _workingDirectory = directory;
            try
            {
                if (ShellIntegration.SupportsIntegration(_profile))
                    _commandMailbox = new FileStream(_commandPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                        4096, FileOptions.DeleteOnClose);
                _connection.Start(launch.Executable, ShellIntegration.Arguments(launch, _promptToken, _commandPath), launch.StartingDirectory);
            }
            catch (Exception error)
            {
                _commandMailbox?.Dispose();
                _commandMailbox = null;
                throw new InvalidOperationException("Could not start shell with a protected command mailbox. No command was submitted.", error);
            }
            _started = true;
        }
    }

    public void Send(string text)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (InputBlocked) return;
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length != 0) PrepareInput();
            _connection.Send(bytes);
        }
    }

    public ShellPromptState PromptState { get { using (_gate.Enter()) return Completion.IsCompleted ? ShellPromptState.Exited : _mailboxPending is not null ? ShellPromptState.Executing : _prompt.State; } }
    public bool? LastCommandSucceeded { get { using (_gate.Enter()) return _prompt.LastCommandSucceeded; } }
    public string? TakeAgentRequest() { using (_gate.Enter()) return _prompt.TakeAgentRequest(); }
    private bool ReservationPending => _mailboxPending?.StartsWith("c:", StringComparison.Ordinal) == true;
    private string? _mailboxPending;
    private bool _mailboxArmed;
    private bool _restoringDraft;
    private bool _draftRestored;
    public void SubmitCommand(string command) => SubmitCommand(command, Guid.NewGuid().ToString("N"));
    private void SubmitCommand(string command, string id)
    {
        using (_gate.Enter())
        {
            if (_owned is not null && _owned.Id != id) throw new InvalidOperationException("Agent using terminal.");
            if (_prompt.State != ShellPromptState.Ready) throw new InvalidOperationException("Wait for shell readiness or use terminal input.");
            if (_mailboxPending is not null) throw new InvalidOperationException("Mailbox restoration is pending.");
            var mailbox = _commandMailbox ?? throw new InvalidOperationException("Protected command mailbox is unavailable. No command was submitted.");
            try
            {
                var bytes = Encoding.UTF8.GetBytes(id + "\n" + command);
                mailbox.Position = 0;
                mailbox.Write(bytes);
                mailbox.SetLength(bytes.Length);
                mailbox.Flush();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _commandMailbox = null;
                mailbox.Dispose();
                throw new InvalidOperationException("Could not write protected command mailbox. No command was submitted. Close and reopen this pane.", error);
            }
            _mailboxPending = id;
            _mailboxArmed = false;
            _prompt.State = ShellPromptState.Executing;
            _connection.Send(Encoding.UTF8.GetBytes("\u001b[24;7~\u001b[24;5~"));
        }
    }

    /// <summary>
    /// Reserves two blank history rows at the native prompt for an inline card, without echo or a command.
    /// Returns null unless the native prompt is ready. The anchor marks the first reserved row.
    /// </summary>
    public TerminalAnchor? ReserveRows()
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (_owned is not null || _mailboxPending is not null || _prompt.State != ShellPromptState.Ready) return null;
            _terminal.ScrollToBottom();
            if (_terminal.IsAlternateScreen) return null;
            var anchor = _terminal.AnchorActiveRow(_terminal.ReadActiveCursorRow());
            SubmitCommand("", "c:" + Guid.NewGuid().ToString("N")[..8]);
            return anchor;
        }
    }
    public long? ReadAnchor(TerminalAnchor anchor)
    {
        lock (_renderGate) using (_gate.Enter()) return _disposeTask is null ? _terminal.ReadAnchor(anchor) : null;
    }
    public void ReleaseAnchor(TerminalAnchor anchor)
    {
        using (_gate.Enter()) { if (_disposeTask is null) _terminal.ReleaseAnchor(anchor); }
    }

    public async Task<TerminalExecutionResult> ExecuteAsync(TerminalExecutionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OwnedCommand owned;
        using (_gate.Enter())
        {
            if (_disposeTask is not null || Completion.IsCompleted) return new(TerminalExecutionStatus.Exited);
            if (_owned is not null || _mailboxPending is not null || _prompt.State == ShellPromptState.Executing) return new(TerminalExecutionStatus.Busy);
            if (_prompt.State != ShellPromptState.Ready)
                return new(TerminalExecutionStatus.Unsupported, Message: "Integrated PowerShell must be ready.");
            owned = new();
            ReleaseOwnedOutputStart();
            _owned = owned;
        }
        using (_gate.Enter())
        {
            try { SubmitCommand(request.Command, owned.Id); }
            catch { ReleaseOwnedOutputStart(); _owned = null; throw; }
        }
        using var cancel = cancellationToken.Register(() =>
        {
            using (_gate.Enter())
            {
                if (_owned != owned) return;
                owned.Interrupted = true;
                _connection.Send([3]);
            }
        });
        using var signalLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var exited = Completion;
        await Task.WhenAny(owned.Completion.Task, exited, CancellationSignal(signalLifetime.Token)).ConfigureAwait(false);
        signalLifetime.Cancel();
        if (Settle() is { } settled) return settled;
        try { await Task.WhenAny(owned.Completion.Task, exited).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false); }
        catch (TimeoutException) { }
        if (Settle() is { } recovered) return recovered;
        using (_gate.Enter())
            return new(TerminalExecutionStatus.InterruptionFailed, owned.Capture.Text,
                Message: "PowerShell did not report readiness after Ctrl+C. Terminal remains agent-owned; use interactive input or close the pane.");

        TerminalExecutionResult? Settle()
        {
            var shellExited = exited.IsCompleted;
            if (owned.Completion.Task.IsCompleted) return owned.Completion.Task.Result;
            if (!shellExited) return null;
            using (_gate.Enter()) { if (_owned == owned) { ReleaseOwnedOutputStart(); _owned = null; } }
            return new(TerminalExecutionStatus.Exited, owned.Capture.Text);
        }
    }
    private static async Task CancellationSignal(CancellationToken token)
    {
        try { await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    public string ReadText()
    {
        using (_gate.Enter())
        {
            ThrowIfClosed();
            return _terminal.ReadText();
        }
    }

    private volatile ShellDirectory? _workingDirectory;

    public ShellDirectory? ReadWorkingDirectory()
    {
        ThrowIfClosed();
        return _workingDirectory;
    }

    private bool IsCurrentFrame(TerminalFrame frame) =>
        _terminal.ContentVersion == frame.ContentVersion && _terminal.ReadPresentedViewport() == frame.Viewport;

    public TerminalFrame ReadFrame()
    {
        lock (_renderGate)
        {
            GhosttyTerminal.FrameCapture capture;
            using (_gate.Enter())
            {
                ThrowIfClosed();
                ScheduleSearchHighlights();
                capture = _terminal.BeginFrameWithPreparedSearch();
            }
            return _terminal.CompleteFrame(capture);
        }
    }

    public void SendKey(uint virtualKey, TerminalModifiers modifiers, TerminalKeyAction action, string? text = null) =>
        SendPhysicalKey(virtualKey, modifiers, action, text, 0, false, TerminalModifiers.None, null);

    public void SendPhysicalKey(uint virtualKey, TerminalModifiers modifiers, TerminalKeyAction action,
        string? text, uint scanCode, bool extended, TerminalModifiers consumedModifiers, uint? layoutCodepoint)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (InputBlocked) return;
            var bytes = _terminal.EncodeKey(virtualKey, modifiers, action, text, scanCode, extended,
                consumedModifiers, layoutCodepoint);
            if (bytes.Length != 0 && action != TerminalKeyAction.Release &&
                virtualKey is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5)) PrepareInput();
            _connection.Send(bytes);
        }
    }

    public bool HasSelection
    {
        get
        {
            using (_gate.Enter())
            {
                ThrowIfClosed();
                return _terminal.HasSelection();
            }
        }
    }

    public bool IsMouseTrackingEnabled
    {
        get
        {
            using (_gate.Enter())
            {
                ThrowIfClosed();
                return _terminal.IsMouseTrackingEnabled;
            }
        }
    }

    public void SendAlternateScroll(int notches)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (InputBlocked || notches == 0) return;
            var sequence = _terminal.EncodeAlternateScroll(notches > 0);
            if (sequence.IsEmpty) return;
            _terminal.ClearSelection();
            for (int i = 0; i < Math.Abs(notches); i++) _connection.Send(sequence);
        }
    }

    /// <summary>Returns true when application mouse tracking owns this event, including filtered events.</summary>
    public bool SendMouse(TerminalMouseEvent mouse, TerminalMouseGeometry geometry, TerminalFrame? displayed = null)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (InputBlocked) return true;
            if (!_terminal.IsMouseTrackingEnabled) return false;
            if ((mouse.Modifiers & TerminalModifiers.Shift) != 0 && !_terminal.ReadShiftCapture())
            {
                if (mouse.Action != TerminalMouseAction.Release) return false;
                mouse = mouse with { Modifiers = mouse.Modifiers & ~TerminalModifiers.Shift };
            }
            var viewport = displayed?.Viewport ?? _terminal.ReadPresentedViewport();
            var activeTop = displayed?.ActiveScreenOffset ?? _terminal.ActiveTop;
            var activeY = mouse.Y - (activeTop - viewport.Offset) * geometry.CellHeight;
            if (mouse.Action == TerminalMouseAction.Release ||
                mouse.Action == TerminalMouseAction.Motion && mouse.Button is (TerminalMouseButton.Left or TerminalMouseButton.Right or
                    TerminalMouseButton.Middle or TerminalMouseButton.Back or TerminalMouseButton.Forward))
                activeY = Math.Clamp(activeY, 0, viewport.Rows * geometry.CellHeight - 1);
            else if (activeY < 0 || activeY >= viewport.Rows * geometry.CellHeight) return true;
            var bytes = _terminal.EncodeMouse(mouse with { Y = activeY }, geometry);
            if (mouse.Action == TerminalMouseAction.Press && bytes.Length != 0) _terminal.ClearSelection();
            if (bytes.Length != 0) _connection.Send(bytes);
            return true;
        }
    }

    public void Paste(string text) => TryPasteFromClipboard(text, allowUnsafe: true);

    /// <summary>False means no input was sent and the user must confirm before retrying.</summary>
    public bool TryPasteFromClipboard(string text, bool allowUnsafe = false)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            if (InputBlocked) return true;
            if (!_terminal.TryEncodeClipboardPaste(text, out var bytes, allowUnsafe)) return false;
            if (bytes.Length != 0) PrepareInput();
            _connection.Send(bytes);
            return true;
        }
    }

    public void SetFocus(bool focused)
    {
        using (_gate.Enter())
        {
            ThrowIfClosed();
            _connection.SendReply(_terminal.EncodeFocus(focused));
        }
    }

    public void SetLightTheme(bool light) => SetTheme(TerminalThemes.Resolve("", light));

    public void SetTheme(TerminalTheme theme) => MutateView(() => { _terminal.SetTheme(theme); DrainHostResponses(); });

    public void Resize(ushort columns, ushort rows, uint cellWidthPx = 0, uint cellHeightPx = 0)
    {
        bool stopped, widthChanged;
        using (EnterWithCursorSettled())
        {
            ThrowIfClosed();
            _terminal.Resize(columns, rows, cellWidthPx, cellHeightPx);
            DrainHostResponses();
            ScheduleHistoryCompression();
            stopped = _stopTask is not null;
            widthChanged = columns != _columns;
            _columns = columns;
        }
        if (stopped) return;
        _connection.Resize(columns, rows);
        if (!widthChanged) return;
        using (_gate.Enter())
        {
            if (_disposeTask is not null || _columns != columns) return;
            _reanchorColumns = columns;
            _reanchorAttempts = 0;
            if (!_reanchorInFlight) SendReanchor();
        }
    }

    // The console host asks for the cursor (CSI 6n) when a program reads it, then sends the answer back as an absolute
    // move. A resize between our answer and that move applies the old cell to the new width, which loses the cursor and
    // misplaces the prompt. The move can span reads, and a program's own query may get no move.
    private static readonly TimeSpan CursorEchoLimit = TimeSpan.FromMilliseconds(50);
    private readonly ManualResetEventSlim _cursorSettled = new(true);
    private long _cursorAnswered;
    internal bool CursorReplyPending => !_cursorSettled.IsSet;

    private TerminalGate.Scope EnterWithCursorSettled()
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var scope = _gate.Enter();
            if (!CursorReplyPending) return scope;
            var remaining = CursorEchoLimit - Stopwatch.GetElapsedTime(Math.Min(started, _cursorAnswered));
            if (remaining <= TimeSpan.Zero)
            {
                _cursorSettled.Set();
                return scope;
            }
            scope.Dispose();
            _cursorSettled.Wait(remaining);
        }
    }

    private static bool IsCursorReport(ReadOnlySpan<byte> reply) => reply is [27, (byte)'[', >= (byte)'0' and <= (byte)'9', .., (byte)'R'];

    private const int ReanchorAttemptLimit = 4;
    private static readonly byte[] ReanchorChord = Encoding.ASCII.GetBytes("\u001b[24;6~");
    private ushort _columns;
    private ushort? _reanchorColumns;
    private bool _reanchorInFlight;
    private int _reanchorAttempts;

    private void SendReanchor()
    {
        if (_reanchorColumns is null || _reanchorAttempts >= ReanchorAttemptLimit || _stopTask is not null || _owned is not null ||
            _mailboxPending is not null || _prompt.State != ShellPromptState.Ready)
        {
            _reanchorColumns = null;
            return;
        }
        try { _connection.Send(ReanchorChord); }
        catch (InvalidOperationException) { _reanchorColumns = null; return; }
        _reanchorInFlight = true;
        _reanchorAttempts++;
    }

    private void MailboxMarker(string message)
    {
        if (message == "mailbox-armed") { _mailboxArmed = _mailboxPending is not null; return; }
        if (!_mailboxArmed || _mailboxPending is not { } pending ||
            message is not ("mailbox-rejected;read" or "mailbox-rejected;format")) return;
        _mailboxArmed = false;
        _mailboxPending = null;
        _prompt.State = ShellPromptState.Ready;
        if (_owned is not { } owned || owned.Id != pending) return;
        ReleaseOwnedOutputStart();
        _owned = null;
        owned.Completion.TrySetResult(new(TerminalExecutionStatus.Completed, owned.Capture.Text, false,
            Message: message.EndsWith(";read", StringComparison.Ordinal)
                ? "Protected command mailbox could not be read. No command was accepted."
                : "Invalid command mailbox. No command was accepted."));
    }

    private void ReanchorMarker(string message)
    {
        if (message.StartsWith("start", StringComparison.Ordinal) || message.StartsWith("ready", StringComparison.Ordinal))
        {
            _reanchorInFlight = false;
            _reanchorColumns = null;
            return;
        }
        if (!message.StartsWith("anchor;", StringComparison.Ordinal)) return;
        _reanchorInFlight = false;
        var seen = message.Split(';').ElementAtOrDefault(1);
        if (_reanchorColumns is { } target && seen != target.ToString(System.Globalization.CultureInfo.InvariantCulture)) SendReanchor();
        else _reanchorColumns = null;
    }

    private void PrepareInput()
    {
        _terminal.ClearSelection();
        _terminal.ScrollToBottom();
    }

    public void ScrollLines(int delta) => MutateView(() => _terminal.ScrollLines(delta));
    public void ScrollTo(long offset) => MutateView(() => _terminal.ScrollTo(offset));
    public void ScrollToBottom() => MutateView(_terminal.ScrollToBottom);
    public void BeginSelection(int column, int row, int clickCount = 1, bool rectangular = false) =>
        MutateView(() => _terminal.BeginSelection(column, row, clickCount, rectangular));
    public void ExtendSelection(int column, int row) => MutateView(() => _terminal.ExtendSelection(column, row));
    public void EndSelection() => MutateView(_terminal.EndSelection);
    public void ClearSelection() => MutateView(_terminal.ClearSelection);

    public string? ReadSelectionText()
    {
        using (_gate.Enter())
        {
            ThrowIfClosed();
            return _terminal.ReadSelectionText();
        }
    }

    private void MutateView(Action change)
    {
        lock (_renderGate) using (_gate.Enter())
        {
            ThrowIfClosed();
            change();
            ScheduleHistoryCompression();
        }
    }

    private const int OutputParseSliceBytes = 2048;

    internal void ProcessOutput(ReadOnlyMemory<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var length = Math.Min(bytes.Length, OutputParseSliceBytes);
            using (_gate.Enter())
            {
                var redraw = Effects.Options is { TaskbarPreview: true, Progress: true } && _prompt.State != ShellPromptState.Ready
                    ? _progress.FindRedraw(bytes.Span[..length]) : null;
                length = redraw ?? length;
                _stream.Write(bytes.Span[..length]);
                if (redraw.HasValue && _prompt.State != ShellPromptState.Ready)
                    _progress.Sample(_terminal, DateTimeOffset.UtcNow, _prompt.State == ShellPromptState.Executing);
                if (CursorReplyPending && _terminal.AtSequenceBoundary()) _cursorSettled.Set();
                foreach (var reply in _terminal.TakeResponses())
                {
                    if (_disposeTask is not null) continue;
                    _connection.SendReply(reply);
                    if (!IsCursorReport(reply)) continue;
                    _cursorAnswered = Stopwatch.GetTimestamp();
                    _cursorSettled.Reset();
                }
            }
            bytes = bytes[length..];
            if (!bytes.IsEmpty) _gate.YieldToWaiters();
        }
        TerminalProtocolEvent[]? events;
        using (_gate.Enter())
        {
            ScheduleHistoryCompression();
            if (_mailboxPending is { } pending && !_restoringDraft && _prompt.State == ShellPromptState.Ready && _prompt.ReadyCommandId == pending)
            {
                _restoringDraft = true;
                _draftRestored = false;
                _connection.Send(Encoding.UTF8.GetBytes("\u001b[24;4~"));
            }
            if (_restoringDraft && _draftRestored)
            {
                _mailboxPending = null;
                _restoringDraft = false;
            }
            if (_mailboxPending is null && _owned is { } owned && _prompt.State == ShellPromptState.Ready && _prompt.ReadyCommandId == owned.Id && owned.Capture.Ended)
            {
                ResolveOwnedOutput(owned);
                _owned = null;
                owned.Completion.TrySetResult(new(owned.Interrupted ? TerminalExecutionStatus.Interrupted : TerminalExecutionStatus.Completed,
                    owned.Capture.Text, _prompt.LastCommandSucceeded, _prompt.LastExitCode,
                    _workingDirectory?.Path, owned.Capture.Truncated));
            }
            events = TakeProtocolDispatch();
        }
        DispatchProtocolEvents(events);
        FlushEffects();
        OutputAvailable?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        using (_gate.Enter()) return new ValueTask(_disposeTask ??= Task.Run(CloseAsync));
    }

    /// <summary>Stops the owned shell while retaining its screen and history for inspection.</summary>
    public ValueTask StopAsync()
    {
        using (_gate.Enter()) return new ValueTask(_stopTask ??= Task.Run(async () =>
            await _connection.DisposeAsync().ConfigureAwait(false)));
    }

    private async Task CloseAsync()
    {
        try
        {
            await StopWorkerAsync().ConfigureAwait(false);
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await _searchOwner.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_renderGate) using (_gate.Enter())
                {
                    _historyIdle?.Dispose();
                    _connection.OutputReceived -= ProcessOutput;
                    ReleaseOwnedOutputStart();
                    _terminal.Dispose();
                    _commandMailbox?.Dispose();
                    _commandMailbox = null;
                }
            }
            finally { _searchOwner.Release(); }
        }
    }

}
