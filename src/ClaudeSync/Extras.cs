using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeSync;

/// <summary>Everything that travels besides the transcript itself.</summary>
public static class Extras
{
    const long MaxFile = 50 * 1024 * 1024;

    /// <summary>Subagent transcripts and tool results: they only appear or grow.</summary>
    public static void SyncFiles(string localSessionDir, string repoFilesDir, Action<string>? log = null)
    {
        CopyLonger(localSessionDir, repoFilesDir, log);
        CopyLonger(repoFilesDir, localSessionDir, log);
    }

    static void CopyLonger(string from, string to, Action<string>? log)
    {
        foreach (var relative in FilesIn(from))
        {
            var source = new FileInfo(Path.Combine(from, relative));
            var target = new FileInfo(Path.Combine(to, relative));
            if (target.Exists && target.Length >= source.Length) continue;
            if (source.Length > MaxFile) { log?.Invoke($"skipped, over 50 MB: {source.FullName}"); continue; }
            Directory.CreateDirectory(target.DirectoryName!);
            source.CopyTo(target.FullName, overwrite: true);
        }
    }

    static IEnumerable<string> FilesIn(string dir) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".sync-tmp", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(dir, f))
        : [];

    /// <summary>
    /// Three-way per file against the hash of the last synced content. A file missing on
    /// one side is copied there: deletions do not travel.
    /// </summary>
    public static void SyncMemory(string localDir, string repoDir, Dictionary<string, string> baseHashes,
        string keyPrefix, string machine, Func<string, DateTimeOffset> repoTime)
    {
        foreach (var name in FilesIn(localDir).Union(FilesIn(repoDir), StringComparer.OrdinalIgnoreCase).ToList())
        {
            var local = Path.Combine(localDir, name);
            var repo = Path.Combine(repoDir, name);
            var mine = File.Exists(local) ? File.ReadAllBytes(local) : null;
            var theirs = File.Exists(repo) ? File.ReadAllBytes(repo) : null;
            var key = keyPrefix + name.Replace('\\', '/');
            baseHashes.TryGetValue(key, out var previous);

            byte[] winner;
            if (mine is null) winner = theirs!;
            else if (theirs is null || mine.AsSpan().SequenceEqual(theirs)) winner = mine;
            else if (Hash(mine) == previous) winner = theirs;
            else if (Hash(theirs) == previous) winner = mine;
            else
            {
                var repoWins = repoTime(repo) > File.GetLastWriteTimeUtc(local);
                winner = repoWins ? theirs : mine;
                var copy = Path.Combine(Path.GetDirectoryName(name) ?? "",
                    $"{Path.GetFileNameWithoutExtension(name)}.{machine}{Path.GetExtension(name)}");
                Write(Path.Combine(localDir, copy), repoWins ? mine : theirs);
                Write(Path.Combine(repoDir, copy), repoWins ? mine : theirs);
            }

            if (mine is null || !mine.AsSpan().SequenceEqual(winner)) Write(local, winner);
            if (theirs is null || !theirs.AsSpan().SequenceEqual(winner)) Write(repo, winner);
            baseHashes[key] = Hash(winner);
        }
    }

    static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    static void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Publishes this machine's prompts and appends the other machines' ones.</summary>
    public static void SyncHistory(string historyFile, string repoHistoryDir, string machine, Config config)
    {
        var own = File.Exists(historyFile) ? Entries(historyFile).ToList() : [];
        var exported = new StringBuilder();
        foreach (var entry in own)
        {
            if ((string?)entry["project"] is not { } project) continue;
            var link = config.Projects
                .Select(p => (p.Key, Canonical: Paths.ToCanonical(project, p.Value.Roots)))
                .FirstOrDefault(x => x.Canonical is not null);
            if (link.Canonical is null) continue;
            var copy = entry.DeepClone().AsObject();
            copy["project"] = link.Canonical;
            copy["projectKey"] = link.Key;
            exported.Append(copy.ToJsonString(Relaxed)).Append('\n');
        }
        Directory.CreateDirectory(repoHistoryDir);
        if (exported.Length > 0)
            File.WriteAllText(Path.Combine(repoHistoryDir, machine + ".jsonl"), exported.ToString());

        var known = own.Select(Identity).ToHashSet();
        var added = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(repoHistoryDir, "*.jsonl"))
        {
            if (Path.GetFileNameWithoutExtension(file).Equals(machine, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var entry in Entries(file))
            {
                if ((string?)entry["projectKey"] is not { } key || !config.Projects.TryGetValue(key, out var link)) continue;
                if (Paths.ToLocal((string?)entry["project"] ?? "", link.Root) is not { } local) continue;
                entry.Remove("projectKey");
                entry["project"] = local;
                if (known.Add(Identity(entry))) added.Append(entry.ToJsonString(Relaxed)).Append('\n');
            }
        }
        if (added.Length == 0) return;
        var existing = File.Exists(historyFile) ? File.ReadAllText(historyFile) : "";
        var separator = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "";
        File.AppendAllText(historyFile, separator + added);
    }

    static string Identity(JsonObject entry) =>
        $"{entry["timestamp"]?.ToJsonString()}|{(string?)entry["sessionId"]}|{(string?)entry["display"]}";

    static IEnumerable<JsonObject> Entries(string file)
    {
        foreach (var line in File.ReadLines(file))
        {
            JsonObject? entry = null;
            try { entry = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { }
            if (entry is not null) yield return entry;
        }
    }
}
