using System.Runtime.CompilerServices;
using AgentTerm.Terminal;

internal static class TestShell
{
    private const string HomeVariable = "AGENT_TERM_SMOKE_HOME";

    // PSReadLine saves history under USERPROFILE. A private folder keeps these commands out of the user's history, and keeps
    // another copy of the suite from saving the same text, which makes Up skip this shell's own newest command.
    [ModuleInitializer]
    internal static void IsolateHome()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable(HomeVariable) is not null) return;
        var home = Directory.CreateTempSubdirectory("agent-term-smoke-home-").FullName;
        var roaming = Directory.CreateDirectory(Path.Combine(home, "AppData", "Roaming")).FullName;
        Directory.CreateDirectory(Path.Combine(home, "AppData", "Local"));
        Environment.SetEnvironmentVariable(HomeVariable, home);
        Environment.SetEnvironmentVariable("USERPROFILE", home);
        Environment.SetEnvironmentVariable("APPDATA", roaming);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(home, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        };
    }

    public static async Task StartLegacyAsync(TerminalSession session)
    {
        session.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (session.PromptState != ShellPromptState.Ready) await Task.Delay(25, timeout.Token);
    }

    // -NoProfile because the user's profile script can live outside USERPROFILE.
    public static ShellProfile Profile { get; } = ShellProfile.Discover()
        .First(profile => profile.Id is "pwsh" or "powershell") with { Arguments = "-NoLogo -NoProfile" };
}
