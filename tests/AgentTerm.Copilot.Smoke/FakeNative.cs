using System.Text.Json;
using System.Text.Json.Serialization;
using AgentTerm.Agents;
using AgentTerm.Copilot;
using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Extensions.AI;
#pragma warning disable GHCP001

sealed class FakeNative : CopilotHarness.INativeSession
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private Action<SessionEvent>? _handler;
    private int _aborts;
    public SessionConfig Config { get; private set; } = null!;
    public List<string> Sent { get; } = [];
    public Func<Task>? Send;
    public Func<Task>? Abort;
    public int Aborts => Volatile.Read(ref _aborts);
    public bool Disposed;

    public static async Task<CopilotHarness.Session> OpenAsync(FakeNative native, IHostTerminal? terminal = null, TimeSpan? drainTimeout = null, Func<Task>? approvalContinuation = null)
    {
        var session = new CopilotHarness.Session((config, _) => { native.Config = config; return Task.FromResult<CopilotHarness.INativeSession>(native); }, drainTimeout, approvalContinuation);
        await session.OpenAsync(new(new AgentLocation(Path.GetTempPath()), "fixture-model", terminal), default);
        return session;
    }
    public static async Task<T> Within<T>(Task<T> task, string message)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))) != task) throw new Exception(message);
        return await task;
    }

    public void Emit(SessionEvent item) => _handler?.Invoke(item);
    public void Idle() => Emit(new SessionIdleEvent { Data = new() });
    public void Error(string message) => Emit(new SessionErrorEvent { Data = new() { Message = message, ErrorType = "fixture" } });
    public void Delta(string text, string id = "message") => Emit(new AssistantMessageDeltaEvent { Data = new() { MessageId = id, DeltaContent = text } });
    public void Final(string text, string id = "message") => Emit(new AssistantMessageEvent { Data = new() { MessageId = id, Content = text } });

    public Task<PermissionDecision> AskPermission(PermissionRequest request) => Config.OnPermissionRequest!(request, new PermissionInvocation());
    public Task<PermissionDecision> AskPermission(string path, string callId) => AskPermission(new PermissionRequestRead { Path = path, Intention = "fixture", ToolCallId = callId });
    public Task<UserInputResponse> AskQuestion(string question, string[]? choices = null, bool? allowFreeform = null) =>
        Config.OnUserInputRequest!(new UserInputRequest { Question = question, Choices = choices, AllowFreeform = allowFreeform }, new UserInputInvocation());
    public async Task<string> RunToolJson(string command, string callId)
    {
        var tool = Config.Tools!.OfType<AIFunction>().Single(t => t.Name == "run_in_terminal");
        var invocation = new ToolInvocation { ToolCallId = callId, ToolName = tool.Name };
        var result = await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["command"] = command })
        {
            Context = new Dictionary<object, object?> { [typeof(ToolInvocation)] = invocation },
        });
        return ((JsonElement)result!).GetRawText();
    }
    public async Task<TerminalExecutionResult> RunTool(string command, string callId) =>
        JsonSerializer.Deserialize<TerminalExecutionResult>(await RunToolJson(command, callId), Json)!;

    IDisposable CopilotHarness.INativeSession.Subscribe(Action<SessionEvent> handler) { _handler = handler; return new Subscription(this); }
    Task CopilotHarness.INativeSession.SendAsync(MessageOptions message, CancellationToken cancellationToken) { Sent.Add(message.Prompt!); return Send?.Invoke() ?? Task.CompletedTask; }
    Task CopilotHarness.INativeSession.AbortAsync(CancellationToken cancellationToken) { Interlocked.Increment(ref _aborts); return Abort?.Invoke() ?? Task.CompletedTask; }
    ValueTask IAsyncDisposable.DisposeAsync() { Disposed = true; return default; }
    private sealed class Subscription(FakeNative owner) : IDisposable { public void Dispose() => owner._handler = null; }
}
