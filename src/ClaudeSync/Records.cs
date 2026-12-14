using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClaudeSync;

/// <summary>
/// Reads and replaces top-level string values of one transcript record without
/// reserialising it, so every other byte of the line survives.
/// </summary>
public static class Records
{
    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string? Get(ReadOnlySpan<byte> line, string property)
    {
        foreach (var (name, start, length) in Scan(line))
            if (name == property)
                return JsonSerializer.Deserialize<string>(line.Slice(start, length));
        return null;
    }

    public static byte[] Rewrite(ReadOnlySpan<byte> line,
        Func<string, string?>? cwd = null, Func<string, string?>? sessionId = null)
    {
        var result = new MemoryStream(line.Length);
        var copied = 0;
        foreach (var (name, start, length) in Scan(line))
        {
            var map = name == "cwd" ? cwd : name == "sessionId" ? sessionId : null;
            if (map is null) continue;
            var value = map(JsonSerializer.Deserialize<string>(line.Slice(start, length))!);
            if (value is null) continue;
            result.Write(line[copied..start]);
            result.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Relaxed)));
            copied = start + length;
        }
        result.Write(line[copied..]);
        return result.ToArray();
    }

    /// <summary>Top-level string properties with the byte range of each value; empty unless the line is one JSON object.</summary>
    static List<(string Name, int Start, int Length)> Scan(ReadOnlySpan<byte> line)
    {
        var found = new List<(string, int, int)>();
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return [];
            string? name = null;
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1) continue;
                if (reader.TokenType == JsonTokenType.PropertyName) name = reader.GetString();
                else if (reader.TokenType == JsonTokenType.String && name is not null)
                    found.Add((name, (int)reader.TokenStartIndex, (int)(reader.BytesConsumed - reader.TokenStartIndex)));
            }
        }
        catch (JsonException)
        {
            return [];
        }
        return found;
    }
}
