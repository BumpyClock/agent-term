using AgentTerm.Terminal;

internal static class DirectoryChecks
{
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("agentterm-directory-");
        try
        {
            var directory = root.CreateSubdirectory("space é # %20").FullName;
            var nested = Directory.CreateDirectory(Path.Combine(directory, "nested")).FullName;
            var profiles = ShellProfile.DiscoverBuiltIn();
            var cmd = profiles.Single(profile => profile.Id == "cmd") with { StartingDirectory = root.FullName };
            foreach (var profile in new[] { TestShell.Profile, profiles.First(profile => profile.Id is "pwsh" or "powershell"), cmd })
            {
                await using var session = new TerminalSession(120, 20, profile);
                session.Start();
                await WaitAsync(session, value => value is not null);
                session.Send(profile.Id == "cmd" ? $"cd /d \"{directory}\"\r" : $"Set-Location -LiteralPath '{directory.Replace("'", "''")}'\r");
                await WaitForPathAsync(session, directory);
                if (profile == TestShell.Profile || profile == cmd)
                {
                    await using var split = new TerminalSession(120, 20, profile);
                    split.Start(session.ReadWorkingDirectory());
                    if (split.ReadWorkingDirectory()?.Path != session.ReadWorkingDirectory()?.Path)
                        throw new Exception("A split must know its directory before its first prompt, so that splitting it again inherits it.");
                    split.Send("cd nested\r");
                    await WaitForPathAsync(split, nested);
                    await using var next = new TerminalSession(120, 20, profile);
                    next.Start(split.ReadWorkingDirectory());
                    next.Send("cd ..\r");
                    await WaitForPathAsync(next, directory);
                    await WaitForPathAsync(session, directory);
                }
                if (profile.Id != "cmd")
                {
                    session.Send("Set-Location HKCU:\\\r");
                    await WaitAsync(session, value => value is null);
                }
            }
            Directory.Delete(nested);
            await using var fallback = new TerminalSession(120, 20, cmd);
            fallback.Start(new ShellDirectory(nested));
            await WaitForPathAsync(fallback, root.FullName);

            var longest = Directory.CreateDirectory(Path.Combine(root.FullName, new string('a', 257 - root.FullName.Length))).FullName;
            await using var deep = new TerminalSession(120, 20, cmd);
            deep.Start(new ShellDirectory(longest));
            deep.Send("cd ..\r");
            await WaitForPathAsync(deep, root.FullName);
            var tooLong = Directory.CreateDirectory(longest + "a").FullName;
            await using var shallow = new TerminalSession(120, 20, cmd);
            shallow.Start(new ShellDirectory(tooLong));
            await WaitForPathAsync(shallow, root.FullName);
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Directory checks passed PowerShell and cmd prompt reports, nested splits, spaces, Unicode, deleted and overlong directory fallback, and non-filesystem clearing.");
    }

    private static Task WaitForPathAsync(TerminalSession session, string path) =>
        WaitAsync(session, value => string.Equals(value?.Path, path, StringComparison.OrdinalIgnoreCase));

    private static async Task WaitAsync(TerminalSession session, Func<ShellDirectory?, bool> expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            while (!expected(session.ReadWorkingDirectory())) await Task.Delay(40, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new Exception($"Directory report did not arrive. Actual {session.ReadWorkingDirectory()}. Screen {session.ReadText()}");
        }
    }
}
