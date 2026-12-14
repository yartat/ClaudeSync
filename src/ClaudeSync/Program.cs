// Probe version: records that it was called, so hooks and detached start can be checked by hand.
var root = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
var log = Path.Combine(root, "claude-sync", "log.txt");
Directory.CreateDirectory(Path.GetDirectoryName(log)!);

void Log(string text) => File.AppendAllText(log, $"{DateTime.Now:O} {text}{Environment.NewLine}");

Log(string.Join(' ', args));
if (args is ["sleep", ..])
{
    Thread.Sleep(TimeSpan.FromSeconds(60));
    Log("sleep done");
}
