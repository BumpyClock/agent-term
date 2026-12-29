using Microsoft.UI.Xaml;

namespace AgentTerm_App;

public partial class App : Application
{
#if DEBUG
    internal const string BuildSuffix = " (Dev)";
#else
    internal const string BuildSuffix = "";
#endif
    internal const string DisplayName = "AgentTerm" + BuildSuffix;

    internal static AgentTerm.Agents.IAgentHarness AgentHarness { get; } = new AgentTerm.Copilot.CopilotHarness();
    private Window? _window;

    public App()
    {
        // Read the saved profile while WinUI builds its application resources.
        _ = Task.Run(static () => TerminalPreferences.Current);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        WindowPlacement.Attach(_window, new WindowStateStore(WindowStateStore.DefaultPath));
        PerformanceCapture.Start(_window.DispatcherQueue);
        _window.Closed += (_, _) => PerformanceCapture.Stop();
        _window.Activate();
    }
}
