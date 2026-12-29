using System.Diagnostics;
using System.Text;
using AgentTerm.Terminal;
using AgentTerm_App.PaneStatus;

internal static class PaneStatusChecks
{
    internal static async Task RunAsync()
    {
        using (var terminal = new GhosttyTerminal())
        {
            var report = Encoding.UTF8.GetBytes("\x1b]7;file://localhost/C:/space%20%C3%A9\x1b\\");
            foreach (var value in report) terminal.Write(new[] { value });
            Check(terminal.ReadWorkingDirectory() == "file://localhost/C:/space%20%C3%A9", "Split OSC reports must survive chunk boundaries.");
            Check(terminal.ReadText() == "", "Directory reports must not appear on screen.");
            terminal.Write("\x1b]7;\a"u8);
            Check(terminal.ReadWorkingDirectory() == "", "An empty directory report must clear metadata.");
        }
        var windows = new ShellProfile("pwsh", "PowerShell", "pwsh.exe", "", "C:\\");
        Check(ShellDirectory.FromReport("file://localhost/C:/space%20%C3%A9", windows)?.Path == "C:\\space é", "URI decoding must preserve spaces and Unicode.");
        Check(ShellDirectory.FromReport("file://localhost/C:/", windows)?.Path == "C:\\", "A shell at a drive root must report its directory.");
        Check(ShellDirectory.FromReport("\"C:\\repo # %20\"", windows)?.Path == "C:\\repo # %20", "Quoted Windows reports from prompt tools must not URI-decode literal percent signs.");
        Check(ShellDirectory.FromReport("file://remote-host/C:/repo", windows) is null, "Remote OSC reports must not trigger local Git.");
        Check(ShellDirectory.FromReport("file://localhost/home/dev/repo", windows with { Id = "wsl:Ubuntu" }) == new ShellDirectory("/home/dev/repo", "Ubuntu"), "WSL reports must retain their distribution.");
        Check(ShellDirectory.FromReport("file://localhost/C:/bad%1Bpath", windows) is null, "Control-containing reports must be rejected.");
        CheckSplitDirectories(windows);
        var oid = new string('a', 40);
        var (renamed, changes) = GitStatusParser.ParseStatus($"# branch.oid {oid}\0# branch.head feature/long\0# branch.ab +2 -3\02 R. N... 100644 100644 100644 {oid} {oid} R100 new\0? old-looking-name\0? untracked\0");
        Check(renamed.Staged && renamed.Untracked && renamed.Ahead == 2 && renamed.Behind == 3, "Renames must consume their source record and tracking counts must survive.");
        var (detached, _) = GitStatusParser.ParseStatus($"# branch.oid {oid}\0# branch.head (detached)\0");
        Check(detached.Kind == GitBranchKind.Detached && detached.BranchLabel == "detached aaaaaaaa", "Detached HEAD must show its short commit.");
        Check(GitStatusParser.ParseLines("2\t1\tname\0-\t-\tnew\0", changes).Lines == new GitLineChanges(2, 1, true), "Binary entries must not contribute line totals.");
        var (_, links) = GitStatusParser.ParseStatus($"# branch.oid {oid}\0# branch.head main\01 MM N... 120000 120000 120000 {oid} {oid} link\0");
        var (linkLines, comparisons) = GitStatusParser.ParseLines("-\t-\tlink\0", links);
        Check(linkLines.Binary && comparisons.Count == 0, "A binary symlink change must not hash the file it points to.");
        await MonitorAsync();
        await SharingAsync();
        await WslSharingAsync();
        await BoundariesAsync();
        var watched = await IdleQueriesPerMinuteAsync(true);
        var unwatched = await IdleQueriesPerMinuteAsync(false);
        Check(watched == 2 && unwatched == 12, $"An idle watched pane must query twice per minute and an unwatched pane every 5 s. Actual: {watched}, {unwatched}.");
        await FileWatcherAsync();
        await RepositoriesAsync();
        Console.WriteLine($"Pane status checks passed native OSC metadata, URI boundaries, Git fixtures, shared repository queries, unchanged-result suppression, and watched scheduling (idle Git queries per minute: {watched} watched, {unwatched} unwatched).");
    }

    private static void CheckSplitDirectories(ShellProfile windows)
    {
        var local = new ShellDirectory(Path.GetTempPath());
        Check(windows.ForSplit(local) == (windows with { StartingDirectory = local.Path }), "A split must launch in the reported directory.");
        Check(windows.ForSplit(null) == windows && windows.ForSplit(local, _ => false) == windows,
            "An unknown or deleted directory must preserve the profile default.");
        var longest = new ShellDirectory(Path.GetPathRoot(local.Path)!.PadRight(258, 'a'));
        Check(windows.ForSplit(longest, _ => true).StartingDirectory == longest.Path &&
            windows.ForSplit(longest with { Path = longest.Path + "a" }, _ => true) == windows,
            "A directory too long to start a process in must preserve the profile default.");

        var wsl = new ShellProfile("wsl:Ubuntu", "Ubuntu", "wsl.exe", "--distribution \"Ubuntu\" --cd ~", windows.StartingDirectory);
        var linux = new ShellDirectory("/home/dev/space é # %20", "Ubuntu");
        var split = wsl.ForSplit(linux, path => path == @"\\wsl.localhost\Ubuntu\home\dev\space é # %20");
        Check(split == (wsl with { Arguments = "--distribution \"Ubuntu\" --cd \"/home/dev/space é # %20\"" }),
            "WSL must receive the Linux path as one argument and retain its Windows launch directory.");
        Check(wsl.ForSplit(linux, _ => false) == wsl, "A missing WSL directory must keep the default --cd ~.");
        Check(wsl.ForSplit(linux with { WslDistribution = "Debian" }, _ => true) == wsl &&
            wsl.ForSplit(local, _ => true) == wsl && windows.ForSplit(linux, _ => true) == windows,
            "Splits must not pass paths between Windows and WSL or between distributions.");
    }

    private sealed class Probe
    {
        private readonly List<(ShellDirectory Directory, TaskCompletionSource<GitResult> Result)> _queries = [];
        private readonly Dictionary<string, Action> _watchers = [];
        internal DateTimeOffset Time;
        internal int Unwatched;
        internal GitStatusHub Hub { get; }

        internal Probe(bool watched = true, GitResult? immediate = null) => Hub = new((directory, _) =>
        {
            var query = new TaskCompletionSource<GitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (immediate is not null) query.SetResult(immediate);
            lock (_queries) _queries.Add((directory, query));
            return query.Task;
        }, directory => new GitRepository(directory.Path.Split('\\')[0], "", ""), (_, repository, changed) =>
        {
            if (!watched) return null;
            lock (_watchers) _watchers[repository!.WorkTree] = changed;
            return new Stop(() => Interlocked.Increment(ref Unwatched));
        }, () => Time);

        internal int Count { get { lock (_queries) return _queries.Count; } }
        internal void Complete(int index, GitResult result) { lock (_queries) _queries[index].Result.SetResult(result); }
        internal void Change(string repository, DateTimeOffset at) { Time = at; lock (_watchers) _watchers[repository](); }
    }

    private sealed class Stop(Action stop) : IDisposable { public void Dispose() => stop(); }

    private static GitResult Clean(string branch = "main") => new(GitQueryState.Ready, new(branch, GitBranchKind.Named, 0, 0, false, false, false, false));

    private static async Task Until(Func<bool> condition, string message)
    {
        for (var attempt = 0; attempt < 1000 && !condition(); attempt++) await Task.Delay(10);
        Check(condition(), message);
    }

    private static async Task Settle(PaneStatusMonitor monitor, ShellDirectory directory, DateTimeOffset now, Probe probe, int expected, string message)
    {
        await Until(() => { monitor.Refresh(directory, true, now); return probe.Count >= expected; }, message);
        await Task.Delay(50);
        monitor.Refresh(directory, true, now);
        Check(probe.Count == expected, message);
    }

    private static async Task MonitorAsync()
    {
        var probe = new Probe();
        var now = DateTimeOffset.UtcNow;
        var first = new ShellDirectory("first");
        var second = new ShellDirectory("second");
        using var monitor = new PaneStatusMonitor(probe.Hub);
        var changes = 0;
        monitor.Changed += () => changes++;
        await Settle(monitor, first, now, probe, 1, "A new directory must query once.");
        monitor.Refresh(second, true, now);
        Check(changes == 2 && monitor.Result.Snapshot is null, "Changing directory must clear Git immediately.");
        probe.Complete(0, Clean("obsolete"));
        await Task.Delay(50);
        Check(monitor.Result.Snapshot is null, "A canceled directory query must not publish stale Git.");
        await Settle(monitor, second, now, probe, 2, "The new directory must query after cancellation completes.");
        probe.Complete(1, Clean());
        await Until(() => monitor.Result == Clean(), "A completed query must publish its result.");
        Check(changes == 3, "A new result must rebuild the header once.");
        await Settle(monitor, second, now + TimeSpan.FromSeconds(20), probe, 2, "Watched repositories must not poll before the fallback interval.");
        probe.Change("second", now + TimeSpan.FromSeconds(21));
        await Settle(monitor, second, now + TimeSpan.FromSeconds(21.1), probe, 2, "Repository changes must wait for the debounce.");
        await Settle(monitor, second, now + TimeSpan.FromSeconds(21.3), probe, 3, "Repository changes must refresh after the debounce.");
        await Task.Delay(700);
        probe.Complete(2, Clean());
        await Settle(monitor, second, now + TimeSpan.FromSeconds(22), probe, 3, "A finished query must settle.");
        Check(changes == 3, "An equal Git result must not rebuild the header.");
        probe.Change("second", now + TimeSpan.FromSeconds(22.5));
        await Settle(monitor, second, now + TimeSpan.FromSeconds(28.5), probe, 3, "Slow queries must back off by ten times their duration.");
        await Settle(monitor, second, now + TimeSpan.FromSeconds(35), probe, 4, "Backed-off changes must still refresh.");
        probe.Complete(3, Clean("dirty"));
        await Until(() => monitor.Result == Clean("dirty"), "A changed result must publish.");
        Check(changes == 4, "A changed result must rebuild the header once.");
        monitor.Refresh(second, false, now + TimeSpan.FromMinutes(5));
        await Task.Delay(50);
        Check(probe.Count == 4, "Hidden panes must not poll.");
        probe.Hub.Paused = true;
        await Settle(monitor, second, now + TimeSpan.FromMinutes(5), probe, 4, "Minimized windows must not poll.");
        probe.Hub.Paused = false;
        await Settle(monitor, second, now + TimeSpan.FromMinutes(5), probe, 5, "Restored panes must refresh stale Git.");
        monitor.Dispose();
        probe.Complete(4, Clean("disposed"));
        await Task.Delay(50);
        Check(monitor.Result == Clean("dirty") && probe.Unwatched == 2, "Disposed panes must reject completions and stop watching.");
    }

    private static async Task SharingAsync()
    {
        var probe = new Probe();
        var now = DateTimeOffset.UtcNow;
        var left = new PaneStatusMonitor(probe.Hub);
        var right = new PaneStatusMonitor(probe.Hub);
        await Until(() =>
        {
            left.Refresh(new("repo\\left"), true, now);
            right.Refresh(new("repo\\right"), true, now);
            return probe.Count == 1 && probe.Hub.EntryCount == 1;
        }, "Panes in one repository must share one entry.");
        probe.Complete(0, Clean());
        await Until(() =>
        {
            left.Refresh(new("repo\\left"), true, now);
            right.Refresh(new("repo\\right"), true, now);
            return left.Result == Clean() && right.Result == Clean();
        }, "A shared query must publish to every pane in the repository.");
        Check(probe.Count == 1, "Panes in one repository must share one Git query.");
        left.Dispose();
        Check(probe.Unwatched == 0 && probe.Hub.EntryCount == 1, "A repository must stay watched while a pane uses it.");
        right.Dispose();
        Check(probe.Unwatched == 1 && probe.Hub.EntryCount == 0, "The last pane leaving a repository must stop watching it.");
    }

    private static async Task BoundariesAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var parent = new GitRepository("parent", "parent/git", "parent/git");
        var nested = new GitRepository("parent/child", "child/git", "child/git");
        GitRepository? childRepository = parent;
        var queries = new List<(ShellDirectory Directory, TaskCompletionSource<GitResult> Completion)>();
        var watchers = new List<(GitRepository? Repository, Action Changed, Stop Lifetime)>();
        var released = 0;
        var located = 0;
        var hub = new GitStatusHub((directory, _) =>
        {
            var completion = new TaskCompletionSource<GitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (queries) queries.Add((directory, completion));
            return completion.Task;
        }, directory =>
        {
            Interlocked.Increment(ref located);
            return directory.Path == "parent" ? parent : childRepository;
        }, (_, repository, changed) =>
        {
            var lifetime = new Stop(() => Interlocked.Increment(ref released));
            lock (watchers) watchers.Add((repository, changed, lifetime));
            return lifetime;
        }, () => now);
        int Count() { lock (queries) return queries.Count; }
        void Complete(int index, GitResult result) { lock (queries) queries[index].Completion.SetResult(result); }
        using var left = new PaneStatusMonitor(hub);
        using var right = new PaneStatusMonitor(hub);
        void Refresh()
        {
            left.Refresh(new("parent"), true, now);
            right.Refresh(new("parent/child"), true, now);
        }
        await Until(() => { Refresh(); return Count() == 1; }, "Parent and child must initially share one query.");
        Check(queries[0].Directory.Path == "parent", "A shared query must target the canonical root.");
        Complete(0, Clean("parent"));
        await Until(() => { Refresh(); return left.Result == Clean("parent") && right.Result == Clean("parent"); }, "Both panes must adopt the parent branch.");
        var scans = located;
        for (var tick = 0; tick < 20; tick++) Refresh();
        Check(scans == located, "Cheap UI polls must not scan repository membership.");
        childRepository = nested;
        now += TimeSpan.FromSeconds(6);
        await Until(() => { Refresh(); return Count() == 2; }, "Nested git init must rebind without a cwd report.");
        Check(queries[1].Directory.Path == "parent/child" && hub.EntryCount == 2, "A nested repository must own its query and entry.");
        Complete(1, Clean("nested"));
        await Until(() => { Refresh(); return right.Result == Clean("nested"); }, "The nested pane must show its own branch.");
        Check(left.Result == Clean("parent") && Count() == 2, "Nested status must never replace the parent branch.");
        now += TimeSpan.FromSeconds(31);
        await Until(() => { Refresh(); return Count() == 4; }, "Each repository must have one due query.");
        childRepository = parent;
        now += TimeSpan.FromSeconds(6);
        await Until(() => { Refresh(); return hub.EntryCount == 1; }, "Removal must release the old entry even while its query is running.");
        for (var index = 2; index < 4; index++) Complete(index, queries[index].Directory.Path == "parent" ? Clean("current") : Clean("obsolete"));
        await Until(() => { Refresh(); return right.Result == Clean("current") && left.Result == Clean("current"); }, "An old in-flight query must not overwrite the rebound pane.");
        Check(released == 1, "Removing the nested repository must release its watcher.");
        left.Dispose(); right.Dispose();
        Check(hub.EntryCount == 0 && released == 2, "Disposal must release every repository reference.");

        childRepository = null;
        using var promoted = new PaneStatusMonitor(hub);
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return hub.EntryCount == 1; }, "A nonrepository must retain membership discovery.");
        await Task.Delay(50);
        Check(Count() == 4 && promoted.Result.State == GitQueryState.NoRepository, "A known nonrepository must not launch a Git query.");
        childRepository = nested;
        now += TimeSpan.FromSeconds(6);
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return Count() == 5; }, "Creation-only watchers must retain the five-second cadence.");
        Complete(4, Clean("promoted"));
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return promoted.Result == Clean("promoted"); }, "Git init must promote the pane.");
        Check(released == 3 && watchers[^1].Repository == nested, "Promotion must replace the creation watcher with a repository watcher.");
        now += TimeSpan.FromSeconds(6);
        watchers[^1].Changed();
        now += TimeSpan.FromMilliseconds(300);
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return Count() == 6; }, "Later edits must refresh through the promoted watcher.");
        Complete(5, Clean("edited"));
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return promoted.Result == Clean("edited"); }, "The watcher refresh must publish.");
        var replacement = nested with { GitDirectory = "replacement/git", CommonDirectory = "replacement/git" };
        childRepository = replacement;
        now += TimeSpan.FromSeconds(6);
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return Count() == 7; }, "Replacing repository metadata must rebind the entry.");
        Complete(6, Clean("replacement"));
        await Until(() => { promoted.Refresh(new("parent/child"), true, now); return promoted.Result == Clean("replacement"); }, "Replacement must publish its own status.");
        Check(released == 4 && hub.EntryCount == 1, "Replacement must release the old metadata watcher.");
        hub.Paused = true;
        scans = located;
        now += TimeSpan.FromMinutes(1);
        promoted.Refresh(new("parent/child"), true, now);
        await Task.Delay(50);
        Check(scans == located && Count() == 7, "Pause must suppress membership scans as well as queries.");
        promoted.Dispose();
        Check(released == 5 && hub.EntryCount == 0, "Promoted and replacement entries must be fully released.");
    }

    private static async Task WslSharingAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var located = new List<ShellDirectory>();
        var queries = new List<ShellDirectory>();
        var repository = new GitRepository("/repo", "/repo/.git", "/repo/.git");
        var branch = "main";
        static GitResult Status(ShellDirectory directory, string branch) => Clean($"{directory.WslDistribution}:{directory.Path}:{branch}");
        var hub = new GitStatusHub((directory, _) =>
        {
            lock (queries) queries.Add(directory);
            return Task.FromResult(Status(directory, branch));
        }, clock: () => now, locateWsl: directory =>
        {
            lock (located) located.Add(directory);
            var found = directory.Path.StartsWith("/linked", StringComparison.Ordinal)
                ? new GitRepository("/linked", "/repo/.git/worktrees/linked", "/repo/.git") : repository;
            return Task.FromResult(new GitRepositoryDiscovery(found, GitQueryState.Ready));
        });
        var path = new ShellDirectory("/repo/subdir", "Ubuntu");
        var root = new ShellDirectory("/repo", "Ubuntu");
        var linkedRoot = new ShellDirectory("/linked", "Ubuntu");
        var debianRoot = new ShellDirectory("/repo", "Debian");
        (PaneStatusMonitor Pane, ShellDirectory Directory, ShellDirectory Worktree)[] panes =
        [
            (new(hub), path, root), (new(hub), path, root), (new(hub), new("/repo/other", "Ubuntu"), root),
            (new(hub), new("/linked/subdir", "Ubuntu"), linkedRoot), (new(hub), new("/repo/subdir", "Debian"), debianRoot)
        ];
        bool AllShow(string expected)
        {
            foreach (var (pane, directory, _) in panes) pane.Refresh(directory, true, now);
            return panes.All(entry => entry.Pane.Result == Status(entry.Worktree, expected));
        }
        await Until(() => AllShow("main"), "Each WSL pane must show the status of its own worktree and distribution.");
        lock (queries) Check(queries.Count == 3 && queries.ToHashSet().SetEquals([root, linkedRoot, debianRoot]),
            $"WSL panes must share one status query per worktree and distribution. Actual: {string.Join(", ", queries)}.");
        lock (located) Check(located.Count(directory => directory == path) == 1, "WSL panes in one directory must share its repository lookup.");
        now += TimeSpan.FromSeconds(6);
        repository = repository with { GitDirectory = "/repo/.GIT", CommonDirectory = "/repo/.GIT" };
        branch = "replaced";
        await Until(() => AllShow("replaced"), "Panes must follow WSL Git metadata that is replaced by a path differing only in case.");
        foreach (var (pane, _, _) in panes) pane.Dispose();
        Check(hub.EntryCount == 0, "Closed WSL panes must release all repository entries.");
        var pendingDiscovery = new TaskCompletionSource<GitRepositoryDiscovery>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceledHub = new GitStatusHub((_, _) => throw new Exception("A disposed pane must not query after discovery."),
            locateWsl: _ => { entered.TrySetResult(); return pendingDiscovery.Task; });
        var canceled = new PaneStatusMonitor(canceledHub);
        canceled.Refresh(path, true, now);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        canceled.Dispose();
        pendingDiscovery.SetResult(new(repository, GitQueryState.Ready));
        await Task.Delay(50);
        Check(canceledHub.EntryCount == 0, "A canceled shared discovery must release membership without querying or publishing.");
    }

    private static async Task<int> IdleQueriesPerMinuteAsync(bool watched)
    {
        var probe = new Probe(watched, Clean());
        var start = DateTimeOffset.UtcNow;
        using var monitor = new PaneStatusMonitor(probe.Hub);
        var directory = new ShellDirectory("idle");
        await Until(() => { monitor.Refresh(directory, true, start); return monitor.Result == Clean(); }, "An idle pane must query once.");
        for (var tick = 1; tick < 240; tick++)
        {
            monitor.Refresh(directory, true, start + TimeSpan.FromMilliseconds(250 * tick));
            await Task.Delay(1);
        }
        return probe.Count;
    }

    private static async Task RepositoriesAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "agentterm-git-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var provider = new GitStatusProvider();
        try
        {
            var availability = await provider.QueryAsync(new(root), default);
            if (availability.State == GitQueryState.Unavailable)
            {
                Console.WriteLine("Real Git fixtures skipped. Git 2.45 or newer is not installed.");
                return;
            }
            await QueriesOnlyReadAsync(provider);
            await Git(root, "init", "-b", "main");
            await Git(root, "config", "user.name", "AgentTerm Test");
            await Git(root, "config", "user.email", "test@example.invalid");
            await Git(root, "config", "core.autocrlf", "false");
            var file = Path.Combine(root, "tracked.txt");
            await File.WriteAllTextAsync(file, "one\ntwo\n");
            await Git(root, "add", "tracked.txt");
            var unborn = await provider.QueryAsync(new(root), default);
            Check(unborn.Snapshot is { Kind: GitBranchKind.Unborn, Staged: true, Lines.Added: 2, Lines.Deleted: 0 },  $"Unborn branches must compare staged content with the empty tree. Actual: {unborn}");
            await Git(root, "commit", "-qm", "initial");
            Check((await provider.QueryAsync(new(root), default)).Snapshot is { Branch: "main", Staged: false, Unstaged: false, Untracked: false, Lines.Added: 0 }, "A committed worktree must show a clean branch.");
            await WatchedRepositoryAsync(provider, root);
            await File.WriteAllTextAsync(file, "one\nchanged\nextra\n");
            await Git(root, "add", "tracked.txt");
            await File.WriteAllTextAsync(file, "one\ntwo\n");
            await File.WriteAllTextAsync(Path.Combine(root, "untracked.txt"), "not counted\n");
            var child = Directory.CreateDirectory(Path.Combine(root, "child")).FullName;
            var canceled = await provider.QueryAsync(new(child), default);
            Check(canceled.Snapshot is { Staged: true, Unstaged: true, Untracked: true, Lines.Added: 0, Lines.Deleted: 0 }, "Staged and unstaged changes must stay visible even when their net line totals cancel, including from a subdirectory.");
            await Git(root, "reset", "--hard", "HEAD");
            await File.WriteAllTextAsync(file, "one\nchanged\nextra\n");
            Check((await provider.QueryAsync(new(child), default)).Snapshot is { Lines.Added: 2, Lines.Deleted: 1 }, "Line totals must cover the whole worktree from a nested directory.");
            await Git(root, "checkout", "--", "tracked.txt");
            await File.WriteAllBytesAsync(file, [0, 1, 2, 3]);
            Check((await provider.QueryAsync(new(root), default)).Snapshot is { Unstaged: true, Lines.Binary: true, Lines.Added: 0, Lines.Deleted: 0 }, "Binary changes must show state without numeric totals.");
            await Git(root, "checkout", "--", "tracked.txt");
            await Git(root, "checkout", "-qb", "other");
            await File.WriteAllTextAsync(file, "other\n");
            await Git(root, "commit", "-qam", "other");
            await Git(root, "checkout", "-q", "main");
            await File.WriteAllTextAsync(file, "main\n");
            await Git(root, "commit", "-qam", "main");
            await Git(root, "branch", "--set-upstream-to", "other");
            Check((await provider.QueryAsync(new(root), default)).Snapshot is { Ahead: 1, Behind: 1 }, "Tracking must use local upstream refs without fetching.");
            await Git(root, "merge", "other", expectedExit: 1);
            Check((await provider.QueryAsync(new(root), default)).Snapshot is { Conflicts: true, Lines: null }, "Unresolved conflicts must suppress aggregate line totals.");
            await Git(root, "merge", "--abort");
            await Git(root, "checkout", "--detach", "-q");
            Check((await provider.QueryAsync(new(root), default)).Snapshot?.Kind == GitBranchKind.Detached, "Real detached HEAD must be identified.");
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            await NestedInitializationAsync(provider, root, outside);
            Check((await provider.QueryAsync(new(outside), default)).Snapshot?.Branch == "nested", "Nested repositories must select their own branch.");
            var notRepository = Directory.CreateDirectory(root + "-outside").FullName;
            try { Check((await provider.QueryAsync(new(notRepository), default)).State == GitQueryState.NoRepository, "Leaving Git must clear its status."); }
            finally { Directory.Delete(notRepository); }
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The index records each file's timestamp, so Git offers to rewrite it when a timestamp is new but the content is not.</summary>
    private static async Task QueriesOnlyReadAsync(GitStatusProvider provider)
    {
        var root = Directory.CreateTempSubdirectory("agentterm-index-").FullName;
        try
        {
            var main = Directory.CreateDirectory(Path.Combine(root, "main")).FullName;
            await Git(main, "init", "-b", "main");
            await Git(main, "config", "user.name", "AgentTerm Test");
            await Git(main, "config", "user.email", "test@example.invalid");
            await Git(main, "config", "core.autocrlf", "false");
            await File.WriteAllTextAsync(Path.Combine(main, "text.txt"), "one\ntwo\n");
            var images = Enumerable.Range(1, 21).Select(i => $"image {i}.bin").ToArray();
            foreach (var image in images) await File.WriteAllBytesAsync(Path.Combine(main, image), [0, 1, 2, 3]);
            await Git(main, "add", ".");
            await Git(main, "commit", "-qm", "initial");
            var linked = Path.Combine(root, "linked");
            await Git(main, "worktree", "add", "-q", "-b", "linked", linked);
            foreach (var worktree in new[] { main, linked })
            {
                var text = Path.Combine(worktree, "text.txt");
                var binary = Path.Combine(worktree, "image 1.bin");
                var gitDirectory = GitRepository.Locate(worktree)!.GitDirectory;
                Directory.CreateDirectory(Path.Combine(worktree, "folder"));
                Task<GitSnapshot?> Query(string state, string folder = "") => QueryReadsOnlyAsync(provider, Path.Combine(worktree, folder), gitDirectory, state);

                foreach (var file in new[] { text, binary }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TimeSpan.FromHours(1));
                var touched = await Query("only new timestamps");
                Check(touched is { Staged: false, Unstaged: false, Untracked: false } && touched.Lines == new GitLineChanges(0, 0, false),
                    $"Files with a new timestamp and the same content must show as clean. Actual: {touched}");

                await File.WriteAllTextAsync(text, "one\ntwo\nthree\n");
                var edited = await Query("an edited file and new timestamps");
                Check(edited is { Staged: false, Unstaged: true } && edited.Lines == new GitLineChanges(1, 0, false),
                    $"An unchanged binary file must not show as a binary change beside a real edit. Actual: {edited}");

                await Git(worktree, "add", "text.txt");
                await File.WriteAllTextAsync(text, "one\ntwo\n");
                var reverted = await Query("a staged edit that the worktree reverts");
                Check(reverted is { Staged: true, Unstaged: true } && reverted.Lines == new GitLineChanges(0, 0, false),
                    $"A staged edit that the worktree reverts must have no net lines. Actual: {reverted}");

                await File.WriteAllBytesAsync(binary, [0, 9]);
                Check((await Query("a changed binary file"))?.Lines is { Binary: true }, "A changed binary file must show as a binary change.");
                foreach (var image in images) await File.WriteAllBytesAsync(Path.Combine(worktree, image), [0, 9]);
                await Git(worktree, "add", "*.bin");
                foreach (var image in images) await File.WriteAllBytesAsync(Path.Combine(worktree, image), [0, 1, 2, 3]);
                Check((await Query("staged binary changes reverted on disk", "folder"))?.Lines is { Binary: false },
                    "Reverted binary changes must not count across batches or from a subdirectory.");
                await File.WriteAllBytesAsync(binary, [0, 7]);
                Check((await Query("a staged binary file that changed again"))?.Lines is { Binary: true },
                    "A staged binary file that the worktree changes again must show as a binary change.");
                await Git(worktree, "config", "diff.relative", "true");
                Check((await Query("a staged binary file under diff.relative", "folder"))?.Lines is { Binary: true },
                    "A binary change must show from a subdirectory when the user's diffs use relative paths.");
                await Git(worktree, "config", "--unset", "diff.relative");
            }
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<GitSnapshot?> QueryReadsOnlyAsync(GitStatusProvider provider, string directory, string gitDirectory, string state)
    {
        var index = Path.Combine(gitDirectory, "index");
        var bytes = await File.ReadAllBytesAsync(index);
        var written = File.GetLastWriteTimeUtc(index);
        var locked = false;
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(gitDirectory, "index.*");
        watcher.Created += (_, change) =>
        {
            if (change.Name == "index.lock") locked = true;
            else if (change.Name == "index.end") delivered.TrySetResult();
        };
        watcher.EnableRaisingEvents = true;
        var result = await provider.QueryAsync(new(directory), default);
        var end = Path.Combine(gitDirectory, "index.end");
        await File.WriteAllTextAsync(end, "");
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        File.Delete(end);
        Check(File.GetLastWriteTimeUtc(index) == written && bytes.SequenceEqual(File.ReadAllBytes(index)),
            $"A status query must not rewrite the user's Git index. State: {state}.");
        Check(!locked && !File.Exists(Path.Combine(gitDirectory, "index.lock")),
            $"A status query must not lock the user's Git index, because the user's own Git command would then fail. State: {state}.");
        Check(result.State == GitQueryState.Ready, $"A status query must succeed. State: {state}. Actual: {result.State}.");
        return result.Snapshot;
    }

    private static async Task NestedInitializationAsync(GitStatusProvider provider, string root, string child)
    {
        var hub = new GitStatusHub(provider.QueryAsync);
        using var parentPane = new PaneStatusMonitor(hub);
        using var childPane = new PaneStatusMonitor(hub);
        var now = DateTimeOffset.UtcNow;
        void Refresh()
        {
            parentPane.Refresh(new(root), true, now);
            childPane.Refresh(new(child), true, now);
        }
        await Until(() => { Refresh(); return parentPane.Result.Snapshot is not null && childPane.Result == parentPane.Result; }, "Real parent and child panes must initially share status.");
        Check(hub.EntryCount == 1, "Real panes must initially share one repository entry.");
        await Git(child, "init", "-b", "nested");
        now += TimeSpan.FromSeconds(6);
        await Until(() => { Refresh(); return childPane.Result.Snapshot?.Branch == "nested"; }, "Real nested git init must rebind without changing either pane's directory.");
        Check(parentPane.Result.Snapshot?.Kind == GitBranchKind.Detached && hub.EntryCount == 2, "Real nested git init must preserve the parent's detached branch.");
        parentPane.Dispose(); childPane.Dispose();
        Check(hub.EntryCount == 0, "Real nested entries must release all watchers.");
    }

    private static async Task FileWatcherAsync()
    {
        var root = Directory.CreateTempSubdirectory("agentterm-watch-").FullName;
        try
        {
            var head = Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".git")).FullName, "HEAD");
            var file = Path.Combine(root, "tracked.txt");
            GitResult Disk() => Clean(File.ReadAllText(head) + " " + File.ReadAllText(file));
            File.WriteAllText(head, "main");
            File.WriteAllText(file, "original");
            var now = DateTimeOffset.UtcNow;
            var hub = new GitStatusHub((_, _) => Task.FromResult(Disk()), clock: () => now);
            var directory = new ShellDirectory(root);
            using var monitor = new PaneStatusMonitor(hub);
            await Until(() => { monitor.Refresh(directory, true, now); return monitor.Result == Clean("main original"); }, "A new pane must show its repository.");
            var shared = await hub.AcquireAsync(directory);
            var later = now + TimeSpan.FromSeconds(29);
            Check(!hub.NeedsRefresh(shared, later), "A quiet repository must be watched instead of polled every few seconds.");
            hub.Release(shared);

            File.WriteAllText(file, "edited");
            await Until(() => { monitor.Refresh(directory, true, later); return monitor.Result == Clean("main edited"); },
                "An edit on disk must reach the pane through the file watcher.");

            now = later;
            later += TimeSpan.FromSeconds(29);
            // Git replaces HEAD by renaming its lock file.
            File.WriteAllText(head + ".lock", "other");
            File.Move(head + ".lock", head, overwrite: true);
            await Until(() => { monitor.Refresh(directory, true, later); return monitor.Result == Clean("other edited"); },
                "A branch switch must reach the pane through the file watcher.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WatchedRepositoryAsync(GitStatusProvider provider, string root)
    {
        var hub = new GitStatusHub(provider.QueryAsync);
        var child = Directory.CreateDirectory(Path.Combine(root, "watched")).FullName;
        // An index older than its files makes git status want to rewrite it, which the pane's queries must not do.
        File.SetLastWriteTimeUtc(Path.Combine(root, ".git", "index"), DateTime.UtcNow - TimeSpan.FromHours(1));
        var now = DateTimeOffset.UtcNow;
        using (var monitor = new PaneStatusMonitor(hub))
        {
            await Until(() => { monitor.Refresh(new(child), true, now); return monitor.Result.State == GitQueryState.Ready; }, "A watched repository must report Git.");
            await Task.Delay(1000);
            var shared = await hub.AcquireAsync(new(child));
            Check(!hub.NeedsRefresh(shared, now + TimeSpan.FromSeconds(29)), "Git's own queries must not mark the repository stale.");
            hub.Release(shared);
        }
        Check(hub.EntryCount == 0, "Closing the last pane must stop watching the repository.");
        Directory.Delete(child);
        var worktree = root + "-worktree";
        await Git(root, "worktree", "add", "-q", "-b", "linked", worktree);
        try
        {
            var linked = GitRepository.Locate(Path.Combine(worktree));
            Check(linked is not null && linked.WorkTree == worktree && Path.GetFileName(linked.CommonDirectory) == ".git" &&
                linked.GitDirectory.Equals(Path.Combine(linked.CommonDirectory, "worktrees", Path.GetFileName(worktree)), StringComparison.OrdinalIgnoreCase),
                $"Linked worktrees must resolve their Git and common directories. Actual: {linked}");
            var common = linked!.CommonDirectory;
            Check(linked.Affects(Path.Combine(linked.GitDirectory, "HEAD")) && linked.Affects(Path.Combine(common, "refs", "heads", "main")) &&
                linked.Affects(Path.Combine(worktree, "tracked.txt")) && !linked.Affects(Path.Combine(common, "objects", "ab", "cdef")) &&
                !linked.Affects(Path.Combine(common, "HEAD")), "Watchers must react to this worktree's HEAD, index, refs and files only.");
            Check(GitRepository.Locate(Path.Combine(root, "nested", "deeper"))?.WorkTree == root, "Subdirectories must resolve their repository root.");
        }
        finally
        {
            await Git(root, "worktree", "remove", "--force", worktree);
        }
    }

    private static Task Git(string directory, params string[] arguments) => Git(directory, arguments, 0);

    private static Task Git(string directory, string command, string argument, int expectedExit) => Git(directory, [command, argument], expectedExit);

    private static async Task Git(string directory, string[] arguments, int expectedExit)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output;
        if (process.ExitCode != expectedExit) throw new Exception(await error);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
