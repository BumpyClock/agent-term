using System.Text.Json;
using AgentTerm.Agents;
using AgentTerm.Copilot;
using AgentTerm.Terminal;

var checks = new CheckRunner(args);
checks.Add("sdk-mapping", SdkMappingChecks.RunAsync);
checks.Add("lifecycle", LifecycleChecks.RunAsync);
checks.Add("delivery-budget", DeliveryBudgetChecks.RunAsync);
checks.Add("tool-start", ToolStart);
checks.Add("tool-results", ToolResults);
checks.Add("tool-malformed-result", MalformedToolResult);
checks.AddOptIn("live-login", "Uses your Copilot sign-in and runs two commands. Run it with --only live-login.", LiveLoginAsync, 180);
return await checks.RunAsync();

static void ToolStart()
{
    var start = CopilotToolPresentation.Start(Guid.NewGuid(), "call-id", "run_in_terminal", new { command = "boat.exe --help", schema = "private" });
    if (start.CallId != "call-id" || start.Detail != "boat.exe --help" || start.Category != ToolCategory.Command) throw new Exception("Typed tool start normalization failed.");
}

static void ToolResults()
{
    foreach (var (result, success, expected, shown) in new (TerminalExecutionResult, bool, WorkStatus, string[])[] {
        (new(TerminalExecutionStatus.Completed, "hello", true, 0, "C:/fixture"), true, WorkStatus.Succeeded, ["hello", "C:/fixture"]),
        (new(TerminalExecutionStatus.Completed, "failed output", false, 1), true, WorkStatus.Failed, ["failed output"]),
        (new(TerminalExecutionStatus.Interrupted), false, WorkStatus.Cancelled, ["Interrupted"]),
        (new(TerminalExecutionStatus.Denied), true, WorkStatus.Cancelled, ["Denied"]) })
    {
        var display = CopilotToolPresentation.Complete("run_in_terminal", JsonSerializer.Serialize(result), success);
        if (display.Status != expected) throw new Exception($"A {result.Status} result must show as {expected}, got {display.Status}.");
        foreach (var text in shown)
            if (!display.Text.Contains(text)) throw new Exception($"A {result.Status} result must show <{text}>, got <{display.Text}>.");
        if (display.Text.Contains('{')) throw new Exception($"A {result.Status} result must not show its JSON, got <{display.Text}>.");
    }
}

static void MalformedToolResult()
{
    if (CopilotToolPresentation.Complete("run_in_terminal", "{schema:secret}", true).Text.Contains("secret")) throw new Exception("Malformed result leaked.");
}

static async Task LiveLoginAsync()
{
    var fixture = Path.Combine(Path.GetTempPath(), "agent-term-copilot-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await using var terminal = new TerminalSession(100, 30); terminal.Start();
        async Task Wait(Func<bool> condition) { while (!condition()) await Task.Delay(25, timeout.Token); }
        await Wait(() => terminal.PromptState == ShellPromptState.Ready);
        var secretMarker = Guid.NewGuid().ToString("N");
        terminal.SubmitCommand("$paneOnly = '" + secretMarker + "'; function PaneProof { Write-Output $paneOnly }; Set-Alias paneProofAlias PaneProof; Set-Location -LiteralPath '" + fixture.Replace("'", "''") + "'");
        await Wait(() => terminal.PromptState == ShellPromptState.Ready);
        var pid = terminal.ProcessId;
        var harness = new CopilotHarness(); var location = new AgentLocation(fixture);
        var description = await harness.DescribeAsync(location, timeout.Token);
        if (!description.Available) throw new Exception(description.Message);
        var proof = new RecordingTerminal(terminal);
        await using var session = await harness.OpenAsync(new(location, Terminal: proof), timeout.Token);
        const string command = "paneProofAlias; (Get-Location).Path; $PID";
        await session.SubmitAsync(new(Guid.NewGuid(), "Call run_in_terminal exactly once with this exact command and report its output. Do not guess the value. Command is " + command), timeout.Token);
        var returned = false; var assistantText = new System.Text.StringBuilder();
        string? startedCall = null, approvedCall = null, executedCall = null;
        await foreach (var item in session.Events(timeout.Token))
        {
            if (item is TextDelta text) assistantText.Append(text.Text);
            if (item is ToolStarted tool && tool.Name == "run_in_terminal") { startedCall = tool.CallId; Console.WriteLine("SDK ToolStarted run_in_terminal " + tool.Detail); }
            if (item is ApprovalRequest request) { approvedCall = request.CallId; await session.RespondAsync(new(request.Request, request.Description == command), timeout.Token); }
            if (item is ToolExecuting executing) executedCall = executing.CallId;
            if (item is ToolOutput output) { Console.WriteLine("SDK result " + output.Text); if (output.Text.Contains(secretMarker)) returned = true; }
            if (item is TurnFailed failed) throw new Exception(failed.Message);
            if (item is TurnCompleted) break;
        }
        if (assistantText.Length == 0) throw new Exception("Real Copilot produced no assistant text.");
        Console.WriteLine("Real Copilot produced assistant text (content omitted).");
        if (startedCall is null || approvedCall != startedCall || executedCall != startedCall)
            throw new Exception($"Approval and execution must name the started call. started={startedCall} approval={approvedCall} executing={executedCall}");
        if (!returned || proof.Calls != 1 || proof.Result is not { Status: TerminalExecutionStatus.Completed } result || !result.Output.Contains(secretMarker) || !result.Output.Contains(fixture) || !result.Output.Contains(pid.ToString()) || terminal.ProcessId != pid) throw new Exception("Actual tool proof missing. Calls=" + proof.Calls + " result=" + JsonSerializer.Serialize(proof.Result));
        Console.WriteLine("Actual host tool result " + JsonSerializer.Serialize(proof.Result));
        Console.WriteLine($"Real Copilot custom tool invocation, shell-only variable/alias/cwd and unchanged ProcessId {pid} passed.");
        var stopTurn = Guid.NewGuid();
        await session.SubmitAsync(new(stopTurn, "Call run_in_terminal with exactly Start-Sleep 60. This is an interruption test."), timeout.Token);
        await foreach (var item in session.Events(timeout.Token))
        {
            if (item is ApprovalRequest request) { await session.RespondAsync(new(request.Request, request.Description == "Start-Sleep 60"), timeout.Token); break; }
            if (item is TurnFailed failed) throw new Exception(failed.Message);
        }
        await Wait(() => terminal.AgentOwnsTerminal);
        await Task.Delay(500, timeout.Token);
        await session.InterruptAsync(stopTurn, timeout.Token);
        var recovered = await terminal.ExecuteAsync(new("paneProofAlias"), timeout.Token);
        if (terminal.AgentOwnsTerminal || terminal.ProcessId != pid || !recovered.Output.Contains(secretMarker)) throw new Exception("Real Copilot interrupt failed to recover original shell.");
        Console.WriteLine("Real Copilot stop interrupted owned Start-Sleep 60 and recovered the same shell and alias.");
        await terminal.StopAsync();
    }
    finally { Directory.Delete(fixture, true); }
}

file sealed class RecordingTerminal(IHostTerminal inner) : IHostTerminal
{
    public int Calls; public TerminalExecutionResult? Result;
    public async Task<TerminalExecutionResult> ExecuteAsync(TerminalExecutionRequest request, CancellationToken cancellationToken = default)
    { Calls++; return Result = await inner.ExecuteAsync(request, cancellationToken); }
}
