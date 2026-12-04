using System.Windows.Media;
using Windows.UI.ViewManagement;
using Pulse.Core;

namespace Pulse.Widgets.Theme;

/// <summary>The accent color the user picked in Windows (Personalization > Colors).</summary>
public static class SystemAccent
{
    private static bool _failureLogged;

    /// <summary>The accent color, or null if Windows does not tell.</summary>
    public static Color? Color()
    {
        try
        {
            var c = new UISettings().GetColorValue(UIColorType.Accent);
            return System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch (Exception ex)
        {
            if (!_failureLogged)
            {
                _failureLogged = true;
                Log.Warn($"Could not read the Windows accent color: {ex.Message}");
            }
            return null;
        }
    }
}
