using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ClaudeSync;

public enum SessionResult { Same, Pushed, Pulled, Forked, Skipped }

/// <summary>
/// One session, both directions. The repo keeps it as append-only gzip parts with
/// the project root replaced by $PROJECT; comparisons happen in that form.
/// </summary>
public static class Sessions
{
    public static SessionResult Sync(string? localFile, string repoSessionDir, ProjectLink link,
        string localProjectsDir, string machine, bool busy)
    {
        var id = Path.GetFileName(repoSessionDir);
        var local = localFile is null ? [] : ReadComplete(ReadShared(localFile));
        var canonical = local.Select(l => Records.Rewrite(l, cwd: c => Paths.ToCanonical(c, link.Roots))).ToList();
        var parts = Directory.Exists(repoSessionDir)
            ? Directory.GetFiles(repoSessionDir, "*.jsonl.gz").Order(StringComparer.Ordinal).ToArray()
            : [];
        // Both sides in the same form: a machine that did not know a path stored it raw, and
        // comparing raw against translated would call every such session diverged, forever.
        var repo = parts.SelectMany(ReadPart)
            .Select(l => Records.Rewrite(l, cwd: c => Paths.ToCanonical(c, link.Roots))).ToList();

        var common = 0;
        while (common < canonical.Count && common < repo.Count && canonical[common].AsSpan().SequenceEqual(repo[common]))
            common++;

        if (common == repo.Count)
        {
            if (common == canonical.Count) return SessionResult.Same;
            WritePart(repoSessionDir, parts.Length + 1, canonical.Skip(common));
            return SessionResult.Pushed;
        }

        // The repo has lines the local file does not: the local file has to change.
        if (busy && localFile is not null) return SessionResult.Skipped;
        var lines = repo.Select(l => Records.Rewrite(l, cwd: c => Paths.ToLocal(c, link.Root))).ToList();
        var diverged = common < canonical.Count;
        if (diverged) Fork(localFile!, id, local, machine);

        if (localFile is null)
        {
            var cwd = lines.Select(l => Records.Get(l, "cwd")).FirstOrDefault(c => c is not null) ?? link.Root;
            var dir = Paths.ProjectDirName(cwd);
            // ponytail: Claude Code shortens longer names with a hash; not reproduced here.
            if (dir.Length > 200) return SessionResult.Skipped;
            localFile = Path.Combine(localProjectsDir, dir, id + ".jsonl");
        }
        WriteAtomic(localFile, Join(lines));
        return diverged ? SessionResult.Forked : SessionResult.Pulled;
    }

    /// <summary>Keeps a diverged local copy as a new session next to the original.</summary>
    static void Fork(string localFile, string id, List<byte[]> local, string machine)
    {
        var newId = Guid.NewGuid().ToString();
        var dir = Path.GetDirectoryName(localFile)!;
        var title = local.Where(l => Records.Get(l, "type") == "custom-title")
            .Select(l => Records.Get(l, "customTitle")).LastOrDefault(t => t is not null) ?? id[..8];
        var lines = local.Select(l => Records.Rewrite(l, sessionId: _ => newId)).ToList();
        lines.Add(JsonSerializer.SerializeToUtf8Bytes(
            new { type = "custom-title", customTitle = $"{title} ({machine})", sessionId = newId }));
        WriteAtomic(Path.Combine(dir, newId + ".jsonl"), Join(lines));

        var files = Path.Combine(dir, id);
        if (!Directory.Exists(files)) return;
        foreach (var file in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dir, newId, Path.GetRelativePath(files, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>Reads a transcript that Claude Code may be writing to.</summary>
    static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = new MemoryStream();
        file.CopyTo(content);
        return content.ToArray();
    }

    /// <summary>Lines ending in '\n'; a half-written last line is left out.</summary>
    static List<byte[]> ReadComplete(byte[] content)
    {
        var lines = new List<byte[]>();
        var start = 0;
        for (int end; (end = Array.IndexOf(content, (byte)'\n', start)) >= 0; start = end + 1)
            lines.Add(content[start..end]);
        return lines;
    }

    static byte[] Join(IEnumerable<byte[]> lines)
    {
        var joined = new MemoryStream();
        foreach (var line in lines)
        {
            joined.Write(line);
            joined.WriteByte((byte)'\n');
        }
        return joined.ToArray();
    }

    static List<byte[]> ReadPart(string path)
    {
        var content = new MemoryStream();
        using (var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
            gzip.CopyTo(content);
        return ReadComplete(content.ToArray());
    }

    static void WritePart(string dir, int number, IEnumerable<byte[]> lines)
    {
        Directory.CreateDirectory(dir);
        using var gzip = new GZipStream(File.Create(Path.Combine(dir, $"{number:D4}.jsonl.gz")), CompressionLevel.SmallestSize);
        gzip.Write(Join(lines));
    }

    static void WriteAtomic(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".sync-tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}
