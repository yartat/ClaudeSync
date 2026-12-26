using System.Diagnostics;
using System.Text;

namespace ClaudeSync;

public static class Commands
{
    static readonly TimeSpan PushInterval = TimeSpan.FromMinutes(2);

    public static int Run(string[] args, ClaudePaths paths, TextWriter output)
    {
        var rest = args.ToList();
        var current = Option(rest, "--current");
        var key = Option(rest, "--key");
        var alias = Option(rest, "--alias");

        switch (rest)
        {
            case ["setup", var url, var machine]:
                return Setup(paths, url, machine, Visibility, output);
            case ["hook", "start"]:
                HookStart(paths, current, output);
                return 0;
            case ["worker"]:
                if (Started(paths))
                    Worker(paths, () => SyncEngine.Run(paths, current), Thread.Sleep);
                return 0;
            case ["sync"]:
                return Report(SyncEngine.Run(paths, current), output);
            case ["exclude", var id] when Guid.TryParse(id, out _):
                return Report(SyncEngine.Run(paths, current, exclude: id), output);
            case ["status"]:
                return Status(paths, output);
            case ["link", var path]:
                return Link(paths, path, key, alias, output);
            case ["open"]:
                return List(paths, output);
            case ["migrate"]:
                return Migrate(paths, apply: false, output);
            case ["migrate", "--apply"]:
                return Migrate(paths, apply: true, output);
            case ["open", var id]:
                return Open(paths, id, output);
            default:
                output.WriteLine("usage: setup <repoUrl> <machine> | sync | exclude <sessionId> | status | link <path> [--key k] [--alias oldRoot] | open [id] | migrate [--apply]");
                return 2;
        }
    }

    /// <summary>
    /// Hooks stay idle until the user has synced once by hand: right after setup there may still
    /// be projects to link, and uploading before that would split sessions.
    /// </summary>
    static bool Started(ClaudePaths paths) => Config.Load(paths) is not null && SyncState.Load(paths).LastSync is not null;

    static string? Option(List<string> args, string name)
    {
        var i = args.IndexOf(name);
        if (i < 0 || i == args.Count - 1) return null;
        var value = args[i + 1];
        args.RemoveRange(i, 2);
        return value;
    }

    public static int Setup(ClaudePaths paths, string url, string machine, Func<string, string?> visibility, TextWriter output)
    {
        var seen = visibility(url);
        if (string.Equals(seen, "PUBLIC", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Refused: that repository is public. Transcripts may contain secrets; use a private repository.");
            return 1;
        }
        if (seen is null)
            output.WriteLine("Warning: could not check that the repository is private. Make sure it is.");

        var repo = Path.Combine(paths.SyncDir, "repo");
        var (code, error) = Directory.Exists(repo)
            ? new Git(repo).Run("remote", "set-url", "origin", url)
            : Git.CloneTo(url, repo);
        if (code != 0)
        {
            output.WriteLine("git failed: " + error);
            return 1;
        }
        var config = new Config(url, Projects.Slug(machine), Config.Load(paths)?.Projects ?? []);
        var (_, foreign) = SyncEngine.LinkDiscovered(paths, config);
        config.Save(paths);

        output.WriteLine($"Set up as '{config.Machine}'. Linked projects:");
        foreach (var (k, link) in config.Projects.OrderBy(p => p.Key))
            output.WriteLine($"  {k} -> {link.Root}" + (link.Aliases.Count > 0 ? $" (also {string.Join(", ", link.Aliases)})" : ""));
        if (foreign.Count > 0)
            output.WriteLine($"Sessions also mention folders that do not exist here; if one is a project above, add it with /sync:link --alias: {string.Join(", ", foreign)}");
        if (Junctions(paths).Any())
            output.WriteLine("Some project folders are links (junctions). Close other sessions and run the migrate verb; see the README.");
        output.WriteLine("Nothing is uploaded, and hooks stay idle, until you run /sync:now. Link any missing projects first.");
        return 0;
    }

    static string? Visibility(string url)
    {
        try
        {
            var start = new ProcessStartInfo("gh", ["repo", "view", url, "--json", "visibility", "-q", ".visibility"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            var text = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? text : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // gh is not installed
    }

    static void HookStart(ClaudePaths paths, string? current, TextWriter output)
    {
        if (!Started(paths)) return;
        var report = SyncEngine.Run(paths, current);
        if (report.Error is not null && report.Error != SyncEngine.Busy)
            output.WriteLine($"ClaudeSync: sync failed ({report.Error.ReplaceLineEndings(" ")}).");
        if (report.Pulled > 0)
            output.WriteLine($"ClaudeSync: {report.Pulled} session(s) arrived from another machine; /sync:open lists them.");
        if (report.Unlinked.Count > 0)
            output.WriteLine($"ClaudeSync: projects with no local folder: {string.Join(", ", report.Unlinked)} (/sync:link).");
        if (report.Shared.Count > 0)
            output.WriteLine($"ClaudeSync: not synced, session folders are links (run migrate): {string.Join(", ", report.Shared)}.");
    }

    /// <summary>
    /// Runs after a reply, detached. Syncs at most once per interval, and always once more
    /// after the last reply, so leaving the machine never strands the final turn.
    /// </summary>
    public static void Worker(ClaudePaths paths, Func<SyncReport> sync, Action<TimeSpan> sleep)
    {
        Directory.CreateDirectory(paths.SyncDir);
        var pending = Path.Combine(paths.SyncDir, "pending");
        File.WriteAllText(pending, "");
        var started = DateTime.MinValue;
        do
        {
            FileStream gate;
            try { gate = new FileStream(Path.Combine(paths.SyncDir, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return; } // the running worker will see the new pending mark
            using (gate)
            {
                SyncReport report;
                do
                {
                    var wait = (SyncState.Load(paths).LastSync ?? DateTime.MinValue.ToUniversalTime()) + PushInterval - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) sleep(wait);
                    started = DateTime.UtcNow;
                    report = sync();
                    if (report.Error == SyncEngine.Busy) sleep(TimeSpan.FromSeconds(10));
                }
                while (report.Error == SyncEngine.Busy || File.GetLastWriteTimeUtc(pending) > started);
            }
        }
        // A reply may have finished between the last check and releasing the lock.
        while (File.GetLastWriteTimeUtc(pending) > started);
    }

    static int Report(SyncReport report, TextWriter output)
    {
        if (report.Error is not null)
        {
            output.WriteLine("Sync failed: " + report.Error);
            return 1;
        }
        output.WriteLine($"Sent {report.Pushed}, received {report.Pulled}, diverged {report.Forked}.");
        if (report.Unlinked.Count > 0)
            output.WriteLine("No local folder for: " + string.Join(", ", report.Unlinked));
        if (report.Shared.Count > 0)
            output.WriteLine($"Not synced, their session folders are links (run migrate): {string.Join(", ", report.Shared)}");
        return 0;
    }

    static int Status(ClaudePaths paths, TextWriter output)
    {
        if (Config.Load(paths) is not { } config)
        {
            output.WriteLine("Not configured. Run /sync:setup <private repo url> <machine name>.");
            return 1;
        }
        var state = SyncState.Load(paths);
        output.WriteLine($"Machine: {config.Machine}\nRepository: {config.RepoUrl}");
        output.WriteLine($"Last sync: {state.LastSync?.ToLocalTime().ToString("g") ?? "never"}");
        if (state.LastError is not null) output.WriteLine("Last error: " + state.LastError);
        output.WriteLine("Projects:");
        foreach (var (k, link) in config.Projects.OrderBy(p => p.Key))
            output.WriteLine($"  {k} -> {link.Root}");
        var repo = Path.Combine(paths.SyncDir, "repo", "projects");
        if (Directory.Exists(repo))
            foreach (var k in Directory.GetDirectories(repo).Select(d => Path.GetFileName(d)!).Where(k => !config.Projects.ContainsKey(k)))
                output.WriteLine($"  {k} -> not linked");
        output.WriteLine($"Arrived and not opened yet: {state.Arrived.Count}");
        return 0;
    }

    static int Link(ClaudePaths paths, string path, string? key, string? alias, TextWriter output)
    {
        if (Config.Load(paths) is not { } config)
        {
            output.WriteLine("Not configured. Run /sync:setup first.");
            return 1;
        }
        var root = Path.GetFullPath(path).TrimEnd('\\');
        if (!Directory.Exists(root))
        {
            output.WriteLine("No such folder: " + root);
            return 1;
        }
        if (key is null)
        {
            var (code, remote) = new Git(root).Run("remote", "get-url", "origin");
            if (code != 0)
            {
                output.WriteLine("The folder has no git remote; name the project with --key <name>.");
                return 1;
            }
            key = Projects.KeyFromRemote(remote);
        }
        else key = Projects.Slug(key);

        var aliases = config.Projects.TryGetValue(key, out var old) ? old.Aliases : [];
        if (alias is not null && !aliases.Contains(alias, StringComparer.OrdinalIgnoreCase)) aliases.Add(alias);
        config.Projects[key] = new ProjectLink(root, aliases);
        config.Save(paths);
        output.WriteLine($"{key} -> {root}" + (aliases.Count > 0 ? $" (also {string.Join(", ", aliases)})" : ""));
        return 0;
    }

    static IEnumerable<DirectoryInfo> Junctions(ClaudePaths paths) => Directory.Exists(paths.Projects)
        ? new DirectoryInfo(paths.Projects).EnumerateDirectories().Where(d => d.LinkTarget is not null)
        : [];

    /// <summary>Turns junctions under projects/ back into real folders. Their targets are only read.</summary>
    static int Migrate(ClaudePaths paths, bool apply, TextWriter output)
    {
        var junctions = Junctions(paths).ToList();
        if (junctions.Count == 0) output.WriteLine("No links under projects.");
        var failed = 0;
        foreach (var link in junctions)
        {
            var target = link.LinkTarget!;
            if (!Directory.Exists(target))
            {
                output.WriteLine($"left alone, target is missing: {link.Name} -> {target}");
                continue;
            }
            output.WriteLine($"{(apply ? "replacing" : "would replace")}: {link.Name} -> {target}");
            if (!apply) continue;
            var temp = link.FullName + ".migrating";
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); // left by an interrupted run
                foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(temp, Path.GetRelativePath(target, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy);
                }
                Directory.CreateDirectory(temp);
                if (!Sizes(target).SequenceEqual(Sizes(temp)))
                    throw new IOException("files changed while copying; close running sessions and retry");
                link.Delete(); // non-recursive: removes the link, never the target
                Directory.Move(temp, link.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
                output.WriteLine($"  failed: {e.Message}");
            }
        }
        if (!apply && junctions.Count > 0) output.WriteLine("Run again with --apply to do it.");
        return failed == 0 ? 0 : 1;
    }

    static IEnumerable<(string, long)> Sizes(string dir) => Directory
        .EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => (Path.GetRelativePath(dir, f), new FileInfo(f).Length))
        .Order();

    static int List(ClaudePaths paths, TextWriter output)
    {
        var arrived = SyncState.Load(paths).Arrived.OrderByDescending(a => a.At).Take(20).ToList();
        if (arrived.Count == 0) output.WriteLine("No new sessions from other machines.");
        foreach (var a in arrived)
            output.WriteLine($"{a.Id}  [{a.Key}]  {a.Title}");
        return 0;
    }

    public static ProcessStartInfo? OpenCommand(ClaudePaths paths, string sessionId)
    {
        // The id ends up in a file name and a command line: accept nothing but id characters.
        if (!sessionId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        if (SyncEngine.Find(paths, sessionId) is not { } file) return null;
        var cwd = File.ReadLines(file)
            .Select(line => Records.Get(Encoding.UTF8.GetBytes(line), "cwd"))
            .FirstOrDefault(c => c is not null);
        if (cwd is null || !Directory.Exists(cwd)) return null;
        return new ProcessStartInfo("claude", ["--desktop", "--resume", sessionId])
        {
            WorkingDirectory = cwd,
            UseShellExecute = true, // a new console: claude refuses to run without a terminal
        };
    }

    static int Open(ClaudePaths paths, string sessionId, TextWriter output)
    {
        if (OpenCommand(paths, sessionId) is not { } start)
        {
            output.WriteLine("Session not found here, or its project folder does not exist.");
            return 1;
        }
        Process.Start(start);
        var state = SyncState.Load(paths);
        state.Arrived.RemoveAll(a => a.Id == sessionId);
        state.Save(paths);
        output.WriteLine("Opening it in the desktop app.");
        return 0;
    }
}
