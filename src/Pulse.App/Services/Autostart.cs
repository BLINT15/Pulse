using Microsoft.Win32;
using Pulse.Core;

namespace Pulse.App.Services;

/// <summary>Where the "start with Windows" entry stands.</summary>
/// <param name="Enabled">Windows will start Pulse at logon.</param>
/// <param name="Path">The exe the entry starts (null without an entry).</param>
/// <param name="DisabledInTaskManager">There is an entry, but it was turned off in Task Manager's Startup apps.</param>
internal sealed record AutostartState(bool Enabled, string? Path, bool DisabledInTaskManager)
{
    /// <summary>The entry starts a different Pulse.exe than the one running (moved or a dev build).</summary>
    public bool PointsElsewhere => Path is not null && !string.Equals(Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// "Start with Windows" through HKCU\...\Run (per user, no admin rights). Task Manager's
/// Startup apps switch lives in ...\Explorer\StartupApproved\Run and is honored: it is
/// read here and cleared when the user turns autostart on in Pulse again.
/// </summary>
internal static class Autostart
{
    private const string ValueName = "Pulse";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static AutostartState Read()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string command || string.IsNullOrWhiteSpace(command))
                return new AutostartState(false, null, false);
            string path = ExePath(command);
            bool disabled = DisabledInTaskManager();
            return new AutostartState(!disabled, path, disabled);
        }
        catch (Exception ex)
        {
            Log.Warn($"Autostart: could not read the Run key: {ex.Message}");
            return new AutostartState(false, null, false);
        }
    }

    /// <summary>Starts the running exe at logon (replacing an entry that pointed elsewhere).</summary>
    public static void Enable()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            run.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
        // Turned off in Task Manager before: the user now asked for it again.
        using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
        Log.Info($"Autostart: on ({exe})");
    }

    public static void Disable()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
        using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
        Log.Info("Autostart: off");
    }

    /// <summary>First start after installing: on, without letting an error stop the start-up.</summary>
    public static void EnableQuietly()
    {
        try { Enable(); }
        catch (Exception ex) { Log.Warn($"Autostart: could not turn on after installing: {ex.Message}"); }
    }

    /// <summary>Uninstalling: removes the entry if it starts this exe (a dev build's entry stays).</summary>
    public static void DisableIfThisExe()
    {
        try
        {
            if (Read() is { Path: { } path } && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                Disable();
        }
        catch
        {
            // The uninstaller must go on regardless.
        }
    }

    /// <summary>
    /// The installed Pulse takes over an entry that starts another copy (an older dev build), so
    /// Windows starts the copy that updates itself.
    /// </summary>
    public static void TakeOverForInstalledCopy()
    {
        try
        {
            var state = Read();
            if (state is { Enabled: true, PointsElsewhere: true })
            {
                Log.Info($"Autostart: the entry started {state.Path}; it now starts the installed copy");
                Enable();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Autostart: could not take the entry over: {ex.Message}");
        }
    }

    public static string Describe()
    {
        var s = Read();
        return s.Path is null
            ? "autostart: off"
            : $"autostart: {(s.Enabled ? "on" : "off")}{(s.DisabledInTaskManager ? " (disabled in Task Manager)" : "")} -> {s.Path}" +
              (s.PointsElsewhere ? $" [NOT this exe: {Environment.ProcessPath}]" : "");
    }

    /// <summary>"C:\x\Pulse.exe" --flag  or  C:\x\Pulse.exe --flag  →  C:\x\Pulse.exe</summary>
    private static string ExePath(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 0 ? command[1..end] : command.Trim('"');
        }
        int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? command[..(exe + 4)] : command;
    }

    /// <summary>Task Manager writes 12 bytes; an odd first byte (03, 07...) means disabled.</summary>
    private static bool DisabledInTaskManager()
    {
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return approved?.GetValue(ValueName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
    }
}
