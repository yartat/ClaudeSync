namespace ClaudeSync;

public record ClaudePaths(string Root)
{
    public static ClaudePaths Detect() => new(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"));

    public string Projects => Path.Combine(Root, "projects");
    public string History => Path.Combine(Root, "history.jsonl");
    public string SyncDir => Path.Combine(Root, "claude-sync");
}

public static class Paths
{
    const string Placeholder = "$PROJECT";

    /// <summary>The folder Claude Code uses under projects/ for a working directory.</summary>
    public static string ProjectDirName(string cwd) =>
        string.Concat(cwd.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));

    /// <summary>$PROJECT[/sub/dir] if cwd is inside one of the roots, otherwise null.</summary>
    public static string? ToCanonical(string cwd, IReadOnlyList<string> roots)
    {
        var path = cwd.TrimEnd('\\', '/');
        foreach (var root in roots.Select(r => r.TrimEnd('\\', '/')).OrderByDescending(r => r.Length))
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Length == root.Length) return Placeholder;
            if (path[root.Length] is '\\' or '/')
                return Placeholder + path[root.Length..].Replace('\\', '/');
        }
        return null;
    }

    public static string? ToLocal(string canonical, string root)
    {
        var trimmed = root.TrimEnd('\\', '/');
        if (canonical == Placeholder) return trimmed;
        return canonical.StartsWith(Placeholder + "/", StringComparison.Ordinal)
            ? trimmed + canonical[Placeholder.Length..].Replace('/', '\\')
            : null;
    }
}
