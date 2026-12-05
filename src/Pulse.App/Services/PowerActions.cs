using System.Diagnostics;
using System.Runtime.InteropServices;
using Pulse.Core;
using Pulse.Core.Settings;

namespace Pulse.App.Services;

/// <summary>
/// What the Home Assistant buttons do on the PC. Shut down and restart go through shutdown.exe
/// with its usual 30 second warning (as HASS.Agent did: "shutdown /a" still cancels them); sleep
/// asks for sleep proper (not hibernation, which the rundll32 trick gives when it is enabled).
/// </summary>
internal static partial class PowerActions
{
    public static string Label(HaCommandKind kind) => kind switch
    {
        HaCommandKind.Sleep => "Alvó mód",
        HaCommandKind.Shutdown => "Leállítás",
        HaCommandKind.Restart => "Újraindítás",
        HaCommandKind.Lock => "Zárolás",
        _ => kind.ToString(),
    };

    public static string Icon(HaCommandKind kind) => kind switch
    {
        HaCommandKind.Sleep => "mdi:sleep",
        HaCommandKind.Shutdown => "mdi:power",
        HaCommandKind.Restart => "mdi:restart",
        HaCommandKind.Lock => "mdi:lock",
        _ => "mdi:gesture-tap-button",
    };

    /// <summary>Any thread. Sleep blocks until the PC wakes, so it runs on its own task.</summary>
    public static void Run(HaCommandKind kind)
    {
        Log.Info($"Home Assistant: {kind} requested");
        switch (kind)
        {
            case HaCommandKind.Sleep:
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500); // let the MQTT reader finish with the message
                    EnableShutdownPrivilege();
                    if (!SetSuspendState(false, false, false))
                        Log.Warn($"Home Assistant: sleep failed (error {Marshal.GetLastPInvokeError()})");
                });
                break;
            case HaCommandKind.Shutdown:
                Start("shutdown.exe", "/s");
                break;
            case HaCommandKind.Restart:
                Start("shutdown.exe", "/r");
                break;
            case HaCommandKind.Lock:
                if (!LockWorkStation()) Log.Warn($"Home Assistant: lock failed (error {Marshal.GetLastPInvokeError()})");
                break;
        }
    }

    private static void Start(string file, string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex) { Log.Error($"Home Assistant: '{file} {arguments}' failed", ex); }
    }

    /// <summary>SetSuspendState needs SeShutdownPrivilege enabled in the token (users have it, disabled).</summary>
    private static unsafe void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out nint token)) return;
        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out long luid)) return;
            var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SePrivilegeEnabled };
            AdjustTokenPrivileges(token, false, &privileges, 0, null, null);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const int TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, SePrivilegeEnabled = 0x2;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, int access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        TokenPrivileges* newState, int bufferLength, void* previousState, int* returnLength);
}
