using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeSync;

public record SyncReport(int Pushed, int Pulled, int Forked, List<string> Unlinked, string? Error);

/// <summary>A session that came from another machine and has not been opened yet.</summary>
public record Arrived(string Id, string Key, string Title, DateTime At);

public record SyncState(Dictionary<string, string> MemoryHashes, DateTime? LastSync, string? LastError, List<Arrived> Arrived)
{
    static string PathOf(ClaudePaths paths) => Path.Combine(paths.SyncDir, "state.json");

    public static SyncState Load(ClaudePaths paths) =>
        (File.Exists(PathOf(paths)) ? JsonSerializer.Deserialize<SyncState>(File.ReadAllText(PathOf(paths))) : null)
        ?? new SyncState([], null, null, []);

    public void Save(ClaudePaths paths)
    {
        Directory.CreateDirectory(paths.SyncDir);
        File.WriteAllText(PathOf(paths), JsonSerializer.Serialize(this));
    }
}

/// <summary>
/// One pass: take the remote state as is, lay this machine's differences on top, push.
/// git never has anything to merge; a rejected push just starts the pass again.
/// </summary>
public static class SyncEngine
{
    static readonly TimeSpan BusyWindow = TimeSpan.FromMinutes(2);

    public const string Busy = "another sync is running";

    public static void Log(ClaudePaths paths, string message)
    {
        Directory.CreateDirectory(paths.SyncDir);
        try { File.AppendAllText(Path.Combine(paths.SyncDir, "log.txt"), $"{DateTime.Now:O} {message}{Environment.NewLine}"); }
        catch (IOException) { } // another process is logging; losing a line is fine
    }

    public static SyncReport Run(ClaudePaths paths, string? currentSessionId, Action? beforePush = null)
    {
        var config = Config.Load(paths);
        if (config is null) return new SyncReport(0, 0, 0, [], "not configured, run /sync:setup");

        Directory.CreateDirectory(paths.SyncDir);
        FileStream gate;
        try { gate = new FileStream(Path.Combine(paths.SyncDir, "sync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return new SyncReport(0, 0, 0, [], Busy); }

        using (gate)
        {
            try
            {
                return Locked(paths, config, currentSessionId, beforePush);
            }
            catch (Exception e)
            {
                Log(paths, e.ToString());
                return Fail(paths, e.Message);
            }
        }
    }

    static SyncReport Fail(ClaudePaths paths, string error)
    {
        (SyncState.Load(paths) with { LastError = error }).Save(paths);
        return new SyncReport(0, 0, 0, [], error);
    }

    static SyncReport Locked(ClaudePaths paths, Config config, string? current, Action? beforePush)
    {
        var git = new Git(Path.Combine(paths.SyncDir, "repo"));
        var arrived = new List<Arrived>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var fetch = git.Run("fetch", "-q", "origin");
            if (fetch.Code != 0) return Fail(paths, "fetch failed: " + fetch.Out);
            var branch = git.Run("symbolic-ref", "--short", "HEAD").Out;
            if (git.Run("rev-parse", "-q", "--verify", "origin/" + branch).Code == 0)
            {
                git.Run("reset", "-q", "--hard", "origin/" + branch);
                git.Run("clean", "-qfd");
            }

            // Fresh copy each attempt: hashes count as synced only once the push succeeds.
            var state = SyncState.Load(paths);
            var hashes = new Dictionary<string, string>(state.MemoryHashes);
            var report = Apply(paths, config, git, current, hashes, arrived);

            git.Run("add", "-A");
            if (git.Run("status", "--porcelain").Out.Length > 0)
            {
                var commit = git.Run("-c", "user.name=ClaudeSync", "-c", "user.email=claudesync@localhost",
                    "commit", "-q", "-m", "sync " + config.Machine);
                if (commit.Code != 0) return Fail(paths, "commit failed: " + commit.Out);
            }
            beforePush?.Invoke();
            var push = git.Run("push", "-q", "origin", "HEAD");
            if (push.Code != 0)
            {
                Log(paths, $"push attempt {attempt} rejected: {push.Out}");
                continue;
            }

            var ids = arrived.Select(a => a.Id).ToHashSet();
            (state with
            {
                MemoryHashes = hashes,
                LastSync = DateTime.UtcNow,
                LastError = null,
                Arrived = [.. state.Arrived.Where(a => !ids.Contains(a.Id)), .. arrived.DistinctBy(a => a.Id)],
            }).Save(paths);
            return report with { Pulled = ids.Count };
        }
        return Fail(paths, "push failed three times, see log.txt");
    }

    static SyncReport Apply(ClaudePaths paths, Config config, Git git, string? current,
        Dictionary<string, string> hashes, List<Arrived> arrived)
    {
        var repoProjects = Path.Combine(git.Dir, "projects");
        var discovered = LinkDiscovered(paths, config);

        int pushed = 0, pulled = 0, forked = 0;
        foreach (var (key, link) in config.Projects)
        {
            var repoSessions = Path.Combine(repoProjects, key, "sessions");
            var rootDir = Path.Combine(paths.Projects, Paths.ProjectDirName(link.Root));
            var dirs = discovered.Where(p => p.Key == key).Select(p => Path.Combine(paths.Projects, p.Dir))
                .Append(rootDir).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var done = new HashSet<string>();
            while (true)
            {
                var local = LocalSessions(dirs);
                var next = local.Keys.Concat(Directory.Exists(repoSessions)
                        ? Directory.GetDirectories(repoSessions).Select(d => Path.GetFileName(d)!)
                        : [])
                    .FirstOrDefault(id => !done.Contains(id));
                if (next is null) break; // a fork adds a new local session, hence the loop
                done.Add(next);

                local.TryGetValue(next, out var file);
                var busy = file is not null
                    && (next == current || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < BusyWindow);
                var result = Sessions.Sync(file, Path.Combine(repoSessions, next), link, paths.Projects, config.Machine, busy);
                if (result == SessionResult.Pushed) pushed++;
                if (result == SessionResult.Pulled) pulled++;
                if (result == SessionResult.Forked) forked++;

                file ??= Find(paths, next);
                if (file is null) continue;
                var dir = Path.GetDirectoryName(file)!;
                if (!dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
                if (result is SessionResult.Pulled or SessionResult.Forked)
                    arrived.Add(new Arrived(next, key, TitleOf(file), DateTime.UtcNow));
                Extras.SyncFiles(Path.Combine(dir, next), Path.Combine(repoSessions, next, "files"), m => Log(paths, m));
            }

            Extras.SyncMemory(Path.Combine(rootDir, "memory"), Path.Combine(repoProjects, key, "memory"),
                hashes, key + "/", config.Machine, path => CommitTime(git, path));
        }
        Extras.SyncHistory(paths.History, Path.Combine(git.Dir, "history"), config.Machine, config);

        var unlinked = Directory.Exists(repoProjects)
            ? Directory.GetDirectories(repoProjects).Select(d => Path.GetFileName(d)!)
                .Where(k => !config.Projects.ContainsKey(k)).Order().ToList()
            : [];
        return new SyncReport(pushed, pulled, forked, unlinked, null);
    }

    /// <summary>Adds a link for every project found here that has a git remote and none yet.</summary>
    public static List<LocalProject> LinkDiscovered(ClaudePaths paths, Config config)
    {
        var discovered = Projects.Discover(paths, config, cwd => GitOutput(cwd, "remote", "get-url", "origin"));
        var linked = false;
        foreach (var project in discovered.Where(p => !config.Projects.ContainsKey(p.Key)))
        {
            var root = GitOutput(project.Cwd, "rev-parse", "--show-toplevel")?.Replace('/', '\\') ?? project.Cwd;
            linked |= config.Projects.TryAdd(project.Key, new ProjectLink(root, []));
        }
        if (linked) config.Save(paths);
        return discovered;
    }

    /// <summary>Session id to transcript; of two copies the longer one.</summary>
    static Dictionary<string, string> LocalSessions(List<string> dirs) => dirs
        .Where(Directory.Exists)
        .SelectMany(d => Directory.GetFiles(d, "*.jsonl"))
        .GroupBy(f => Path.GetFileNameWithoutExtension(f))
        .ToDictionary(g => g.Key, g => g.OrderByDescending(f => new FileInfo(f).Length).First());

    public static string? Find(ClaudePaths paths, string sessionId) => Directory.Exists(paths.Projects)
        ? Directory.EnumerateDirectories(paths.Projects)
            .Select(d => Path.Combine(d, sessionId + ".jsonl")).FirstOrDefault(File.Exists)
        : null;

    static string TitleOf(string file)
    {
        string? title = null, firstPrompt = null;
        foreach (var line in File.ReadLines(file))
        {
            if (line.Contains("\"custom-title\""))
                title = Records.Get(Encoding.UTF8.GetBytes(line), "customTitle") ?? title;
            else if (firstPrompt is null && line.Contains("\"type\":\"user\""))
            {
                try { firstPrompt = (string?)JsonNode.Parse(line)?["message"]?["content"]; }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            }
        }
        var text = (title ?? firstPrompt ?? "(no title)").ReplaceLineEndings(" ");
        return text.Length > 60 ? text[..60] : text;
    }

    static string? GitOutput(string cwd, params string[] args)
    {
        if (!Directory.Exists(cwd)) return null;
        var (code, output) = new Git(cwd).Run(args);
        return code == 0 && output.Length > 0 ? output : null;
    }

    static DateTimeOffset CommitTime(Git git, string path)
    {
        var (code, output) = git.Run("log", "-1", "--format=%ct", "--", Path.GetRelativePath(git.Dir, path));
        return code == 0 && long.TryParse(output, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue;
    }
}
