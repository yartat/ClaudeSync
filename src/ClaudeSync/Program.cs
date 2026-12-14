using ClaudeSync;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);
var paths = ClaudePaths.Detect();
try
{
    return Commands.Run(args, paths, Console.Out);
}
catch (Exception e)
{
    SyncEngine.Log(paths, e.ToString());
    Console.WriteLine("ClaudeSync failed: " + e.Message);
    return 1;
}
