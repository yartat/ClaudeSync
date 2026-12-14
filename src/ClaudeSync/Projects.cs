using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ClaudeSync;

/// <summary>Where a project lives on this machine, plus folders it lived in elsewhere.</summary>
public record ProjectLink(string Root, List<string> Aliases)
{
    [JsonIgnore]
    public List<string> Roots => [Root, .. Aliases];
}

public record Config(string RepoUrl, string Machine, Dictionary<string, ProjectLink> Projects)
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    static string PathOf(ClaudePaths paths) => Path.Combine(paths.SyncDir, "config.json");

    public static Config? Load(ClaudePaths paths) =>
        File.Exists(PathOf(paths)) ? JsonSerializer.Deserialize<Config>(File.ReadAllText(PathOf(paths))) : null;

    public void Save(ClaudePaths paths)
    {
        Directory.CreateDirectory(paths.SyncDir);
        File.WriteAllText(PathOf(paths), JsonSerializer.Serialize(this, Indented));
    }
}

public record LocalProject(string Key, string Dir, string Cwd);

public static partial class Projects
{
    [GeneratedRegex("scratch-workspaces|AppData-Local-Temp|claude-worktrees")]
    private static partial Regex Ignored();

    public static string KeyFromRemote(string url)
    {
        var s = url.Trim();
        var scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        var at = s.IndexOf('@');
        if (at >= 0) s = s[(at + 1)..];
        // scp style "host:owner/repo" and "host:port/owner/repo"
        s = Regex.Replace(s, @"^([^/:]+):(\d+/)?", "$1/");
        s = s.TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return Slug(string.Join("__", s.Split('/', StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>A name that is safe as a folder in the data repo.</summary>
    public static string Slug(string name) =>
        string.Concat(name.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-'));

    public static List<LocalProject> Discover(ClaudePaths paths, Config config, Func<string, string?> remoteOf)
    {
        var found = new List<LocalProject>();
        if (!Directory.Exists(paths.Projects)) return found;
        foreach (var dir in new DirectoryInfo(paths.Projects).EnumerateDirectories())
        {
            if (Ignored().IsMatch(dir.Name) || IsBroken(dir.FullName)) continue;
            // A folder can hold sessions copied from another machine: try every path it mentions.
            foreach (var cwd in CwdsOf(dir.FullName))
            {
                var key = config.Projects
                    .SelectMany(p => p.Value.Roots.Select(root => (p.Key, Root: root)))
                    .Where(x => Paths.ToCanonical(cwd, [x.Root]) is not null)
                    .OrderByDescending(x => x.Root.Length)
                    .Select(x => x.Key)
                    .FirstOrDefault();
                if (key is null && remoteOf(cwd) is { Length: > 0 } remote) key = KeyFromRemote(remote);
                if (key is null) continue;
                found.Add(new LocalProject(key, dir.Name, cwd));
                break;
            }
        }
        return found;
    }

    /// <summary>A junction whose target is gone: it looks like a folder and fails on every use.</summary>
    public static bool IsBroken(string dir) =>
        new DirectoryInfo(dir).LinkTarget is { } target && !Directory.Exists(target);

    /// <summary>The working directory each session in the folder started in, newest session first.</summary>
    public static IEnumerable<string> CwdsOf(string dir)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc))
            if (FirstCwd(file.FullName) is { } cwd && seen.Add(cwd))
                yield return cwd;
    }

    static string? FirstCwd(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
            if (line.Contains("\"cwd\"") && Records.Get(Encoding.UTF8.GetBytes(line), "cwd") is { } cwd)
                return cwd;
        return null;
    }
}
