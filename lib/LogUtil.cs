using System;
using System.Diagnostics;
using BepInEx.Logging;
using JetBrains.Annotations;

namespace SilklessLib;

public static class LogUtil
{
    public static ManualLogSource ConsoleLogger;

    [UsedImplicitly] public static Action<string> OnLog;
    [UsedImplicitly] public static Action<string> OnPopup;

    [UsedImplicitly] public static Action<string> OnDebug;
    [UsedImplicitly] public static Action<string> OnPopupDebug;
    [UsedImplicitly] public static Action<string> OnInfo;
    [UsedImplicitly] public static Action<string> OnPopupInfo;
    [UsedImplicitly] public static Action<string> OnError;
    [UsedImplicitly] public static Action<string> OnPopupError;
    [UsedImplicitly] public static Action<string> OnWarning;
    [UsedImplicitly] public static Action<string> OnPopupWarning;

    public static void LogDebug(string message, bool popup = false, ManualLogSource logger = null)
    {
        if (!SilklessConfig.PrintDebugOutput) return;

        LogBase(message, "DEBUG", OnDebug, OnPopupDebug, popup);
        (logger ?? ConsoleLogger)?.LogDebug(message);
    }

    public static void LogInfo(string message, bool popup = false, ManualLogSource logger = null)
    {
        LogBase(message, "INFO", OnInfo, OnPopupInfo, popup);
        (logger ?? ConsoleLogger)?.LogInfo(message);
    }

    public static void LogError(string message, bool popup = true, ManualLogSource logger = null)
    {
        LogBase(message, "ERROR", OnError, OnPopupError, popup);
        (logger ?? ConsoleLogger)?.LogError(message);
    }

    public static void LogError(Exception e, bool popup = true, ManualLogSource logger = null) => LogError(e.ToString(), popup, logger);

    public static void LogWarning(string message, bool popup = false, ManualLogSource logger = null)
    {
        LogBase(message, "WARNING", OnWarning, OnPopupWarning, popup);
        (logger ?? ConsoleLogger)?.LogWarning(message);
    }

    public static string LogBase(string message, string category = "BASE", Action<string> onLogCategory = null, Action<string> onPopupCategory = null, bool popup = false)
    {
        string caller = new StackTrace().GetFrame(1)?.GetMethod()?.DeclaringType?.Name ?? "unknown";
        string method = new StackTrace().GetFrame(1)?.GetMethod()?.Name ?? "unknown";
        string s = $"[{category}] {caller}/{method}:  {message}";

        OnLog?.Invoke(s);
        onLogCategory?.Invoke(s);
        if (popup) OnPopup?.Invoke(s);
        if (popup) onPopupCategory?.Invoke(s);
        return s;
    }
}