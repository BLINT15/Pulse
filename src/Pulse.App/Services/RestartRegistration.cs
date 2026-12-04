using System.Runtime.InteropServices;
using Pulse.Core;

namespace Pulse.App.Services;

/// <summary>
/// Asks Windows (Windows Error Reporting) to start Pulse again after a crash or a hang. Windows
/// only does so for a process that ran at least 60 s, which also prevents a restart loop when
/// something fails right at start-up. Not after updates or reboots: autostart covers those.
/// </summary>
internal static partial class RestartRegistration
{
    private const uint RESTART_NO_PATCH = 4;
    private const uint RESTART_NO_REBOOT = 8;

    /// <param name="arguments">The command line the restarted Pulse gets (without the exe).</param>
    public static void Register(string arguments)
    {
        int hr = RegisterApplicationRestart(arguments, RESTART_NO_PATCH | RESTART_NO_REBOOT);
        if (hr != 0) Log.Warn($"RegisterApplicationRestart failed: 0x{hr:X8}");
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string commandLine, uint flags);
}
