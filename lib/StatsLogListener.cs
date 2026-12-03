using BepInEx.Logging;

namespace SilklessLib;

public class StatsLogListener(string logFilePath) : DiskLogListener(logFilePath)
{
    public static ManualLogSource StatsLogger = Logger.CreateLogSource("Stats");
    public new void LogEvent(object sender, LogEventArgs args)
    {
        if (args.Source != StatsLogger)
        {
            return;
        }
        base.LogEvent(sender, args);
    }
}
    