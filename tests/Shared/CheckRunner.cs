using System.Diagnostics;
using System.Reflection;

internal sealed class CheckRunner(IEnumerable<string> args)
{
    private sealed record Entry(string Name, Func<Task> Body, TimeSpan Timeout, string? SkipReason, bool OptIn);

    private const int DefaultTimeoutSeconds = 120;
    private readonly List<string> _args = [.. args];
    private readonly List<Entry> _entries = [];
    private readonly List<(string Name, string Error)> _failures = [];
    private List<Entry>? _selected;
    private int _passed, _skipped;

    internal void Add(string name, Action body, int timeoutSeconds = DefaultTimeoutSeconds) =>
        Add(name, () => { body(); return Task.CompletedTask; }, timeoutSeconds);

    internal void Add(string name, Func<Task> body, int timeoutSeconds = DefaultTimeoutSeconds) =>
        Register(new(name, body, TimeSpan.FromSeconds(timeoutSeconds), null, false));

    internal void AddOptIn(string name, string reason, Func<Task> body, int timeoutSeconds = DefaultTimeoutSeconds) =>
        Register(new(name, body, TimeSpan.FromSeconds(timeoutSeconds), reason, true));

    internal void Skip(string name, string reason) =>
        Register(new(name, () => Task.CompletedTask, TimeSpan.Zero, reason, false));

    internal string? Option(string name)
    {
        var index = _args.IndexOf(name);
        if (index < 0 || index + 1 == _args.Count) return null;
        var value = _args[index + 1];
        if (value.Length == 0 || value.StartsWith("--", StringComparison.Ordinal)) return null;
        _args.RemoveRange(index, 2);
        return value;
    }

    internal int? Resolve()
    {
        if (_selected is not null) return null;
        var only = Option("--only");
        var list = _args.Remove("--list");
        if (_args.Count > 0) return Reject($"Unknown or incomplete argument <{_args[0]}>. Use --list, or --only <text>.");
        var selected = _entries;
        if (only is not null)
        {
            var exact = _entries.Find(entry => entry.Name.Equals(only, StringComparison.OrdinalIgnoreCase));
            selected = exact is null
                ? _entries.FindAll(entry => entry.Name.Contains(only, StringComparison.OrdinalIgnoreCase))
                : [exact.OptIn ? exact with { SkipReason = null } : exact];
            if (selected.Count == 0) return Reject($"No check matches <{only}>. Use --list to see the names.");
        }
        if (list)
        {
            foreach (var entry in selected)
                Console.WriteLine(entry.SkipReason is null ? entry.Name : $"{entry.Name} (skipped: {entry.SkipReason})");
            return 0;
        }
        if (only is not null && selected.TrueForAll(entry => entry.SkipReason is not null))
            return Reject($"<{only}> matches only skipped checks, so nothing ran. " +
                string.Join(" ", selected.Select(entry => $"{entry.Name}: {entry.SkipReason}")));
        _selected = selected;
        return null;
    }

    internal async Task<int> RunAsync()
    {
        if (Resolve() is { } code) return code;
        for (var index = 0; index < _selected!.Count; index++)
        {
            var entry = _selected[index];
            if (entry.SkipReason is not null)
            {
                _skipped++;
                Console.WriteLine($"SKIP {entry.Name}. {entry.SkipReason}");
                continue;
            }
            Console.WriteLine($"RUN  {entry.Name}");
            var elapsed = Stopwatch.StartNew();
            var next = index + 1;
            try
            {
                await using (var deadline = new Timer(_ => EndBlockedRun(entry, next), null, entry.Timeout, Timeout.InfiniteTimeSpan))
                {
                    await entry.Body();
                }
                _passed++;
                Console.WriteLine($"PASS {entry.Name} ({elapsed.Elapsed.TotalSeconds:F1} s)");
            }
            catch (Exception error) { Fail(entry.Name, error.ToString()); }
        }
        return Summarize();
    }

    internal static async Task RunSelfAsync(int timeoutSeconds, params string[] arguments)
    {
        var executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var command = string.Join(' ', arguments);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"The child process <{command}> did not exit within {timeoutSeconds} s.");
        }
        if (process.ExitCode != 0) throw new Exception($"The child process <{command}> ended with exit code {process.ExitCode}. Its output is above.");
    }

    private void Register(Entry entry)
    {
        if (_entries.Exists(existing => existing.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Two checks are named {entry.Name}.");
        _entries.Add(entry);
    }

    private void Fail(string name, string error)
    {
        _failures.Add((name, error));
        Console.WriteLine($"FAIL {name}. {error}");
    }

    private void EndBlockedRun(Entry entry, int next)
    {
        Console.Error.WriteLine($"FAIL {entry.Name}. Timed out after {entry.Timeout.TotalSeconds:F0} s. Stopping this suite.");
        foreach (var pending in _selected!.Skip(next)) Console.WriteLine($"NOT RUN {pending.Name}");
        Environment.Exit(1);
    }

    private int Summarize()
    {
        Console.WriteLine($"{Assembly.GetExecutingAssembly().GetName().Name}: {_passed} passed, {_failures.Count} failed, {_skipped} skipped.");
        foreach (var (name, error) in _failures) Console.WriteLine($"  FAILED {name}: {error.Split('\n')[0].TrimEnd()}");
        return _failures.Count == 0 ? 0 : 1;
    }

    private static int Reject(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
