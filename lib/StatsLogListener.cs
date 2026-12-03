using BepInEx.Logging;

namespace SilklessLib;

public class StatsLogListener(string logFilePath) : DiskLogListener(logFilePath, LogLevel.All)
{
    public static ManualLogSource StatsLogger = Logger.CreateLogSource("Stats");
}
    