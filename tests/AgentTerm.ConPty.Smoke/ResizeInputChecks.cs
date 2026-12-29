using AgentTerm.Agents;
using AgentTerm.Terminal;

internal static class ResizeInputChecks
{
    internal static async Task RunAsync()
    {
        await using var session = new TerminalSession(120, 30, TestShell.Profile);
        session.Start();
        async Task Ready()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { while (session.PromptState != ShellPromptState.Ready) await Task.Delay(25, timeout.Token); }
            catch (OperationCanceledException) { throw new Exception("Resize input timeout.\n" + session.ReadText()); }
        }
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message + "\n" + session.ReadText());
        }
        string Text() => session.ReadText().Replace("\r", "");

        await Ready();
        // A fixed prompt, because the default one is as long as the user's home folder and decides where rows wrap.
        const string prompt = "PS fixture> ";
        var fixture = await session.ExecuteAsync(new("$global:__AgentTermPrompt = { '" + prompt + "' }"));
        Check(fixture.Succeeded == true, "Fixture prompt must install.");
        var longCommand = "# " + new string('x', 6000) + "\nWrite-Output ('long-' + 'transport-done')";
        session.SubmitCommand(longCommand);
        await Ready();
        Check(Text().Contains("long-transport-done"), "Long multiline input must execute.");
        var history = new System.Text.StringBuilder();
        var totalRows = session.ReadFrame().Viewport.TotalRows;
        for (long row = 0; row < totalRows; row += 30)
        {
            session.ScrollTo(row);
            var frame = session.ReadFrame();
            foreach (var cell in frame.Cells) history.Append(cell.Text);
        }
        session.ScrollToBottom();
        Check(history.ToString().Contains(new string('x', 120)), "Long command echo must remain in scrollback.");
        session.SubmitCommand("echo resize-input-short");
        await Ready();
        session.SubmitCommand("Write-Output ('blank-' + 'before'); Write-Output ''; Write-Output ''; Write-Output ('blank-' + 'after')");
        await Ready();
        void CheckHistory(int width)
        {
            var echo = string.Join("\n", (prompt + "echo resize-input-short").Chunk(width).Select(row => new string(row)));
            Check(Text().Contains("\n" + echo + "\nresize-input-short\n"), $"Short command and output must remain adjacent after long transport at {width} columns.");
            Check(Text().Contains("blank-before\n\n\nblank-after"), "Two intentional blank output rows must survive unchanged.");
        }
        CheckHistory(120);
        foreach (var width in new ushort[] { 72, 30, 120 })
        {
            session.Resize(width, 30);
            CheckHistory(width);
            await Task.Delay(350);
            CheckHistory(width);
        }

        var unicode = await session.ExecuteAsync(new("using namespace System.Collections.Generic\n$value = [List[string]]::new()\n$value.Add('界🦉 café')\n$value[0]\n'capture-before'; ''; ''; 'capture-after'"));
        Check(unicode.Status == TerminalExecutionStatus.Completed && unicode.Succeeded == true, "Unicode multiline input with a first-statement directive must complete.");
        var output = unicode.Output.Replace("\r", "");
        Check(output.Contains("界🦉 café") && output.Contains("capture-before\n\n\ncapture-after"), "Capture must preserve Unicode and intentional interior blank rows.");
        Check(!output.Contains("using namespace") && !output.Contains("Command started [") && !output.Contains("Command ended ["), "Capture markers must exclude command echo and bookkeeping.");

        session.SubmitCommand("Write-Output ('history-' + (++$global:resizeInputHistory))");
        await Ready();
        session.Send("\u001b[A\r");
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            try { while (!Text().Contains("history-2") || session.PromptState != ShellPromptState.Ready) await Task.Delay(25, timeout.Token); }
            catch (OperationCanceledException) { throw new Exception("Up must recall the command that was just submitted.\n" + session.ReadText()); }
        Check(!Text().Contains("not recognized"), "Legacy history must recall the real command, not its transport.");
        Console.WriteLine("Long transport, immediate/delayed resize adjacency, blank output, Unicode/multiline capture and Legacy history passed.");
    }
}
