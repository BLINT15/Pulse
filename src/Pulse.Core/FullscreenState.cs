using System.Runtime.InteropServices;

namespace Pulse.Core;

public static partial class FullscreenState
{
    /// <summary>
    /// True while a full-screen app, a D3D full-screen game or presentation mode is in front
    /// (QUNS_BUSY 2, QUNS_RUNNING_D3D_FULL_SCREEN 3, QUNS_PRESENTATION_MODE 4). Windows does not
    /// say on which monitor, so it applies to all of them.
    /// </summary>
    public static bool AppInFront() => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);
}
