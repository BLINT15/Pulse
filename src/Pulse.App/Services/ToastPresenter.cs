using System.Security;
using Microsoft.Win32;
using Pulse.Core;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Pulse.App.Services;

/// <summary>A button on a Windows notification: what it reports when pressed, and its label.</summary>
internal sealed record ToastButton(string Action, string Title);

/// <summary>
/// Windows notifications with an image and buttons (the tray balloon has neither), for the
/// notifications Home Assistant sends. An installed copy notifies under the Start menu shortcut's
/// app id (Velopack sets "velopack.{AppId}" on it); a dev build registers its own. Button presses
/// arrive through the notification's Activated event while Pulse runs. Thread-safe.
/// </summary>
internal sealed class ToastPresenter
{
    private const string DevAppId = "Pulse.Dev";
    private readonly ToastNotifier? _notifier;
    private readonly List<ToastNotification> _shown = []; // keeps the Activated handlers alive
    private readonly object _gate = new();

    public ToastPresenter(string? installedAppId)
    {
        AppId = installedAppId is { Length: > 0 } id ? "velopack." + id : RegisterDevAppId();
        try
        {
            _notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            Log.Info($"Notifications: app id {AppId} ({_notifier.Setting})");
        }
        catch (Exception ex)
        {
            Log.Warn($"Notifications: Windows notifications are not available ({ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message})");
        }
    }

    public string AppId { get; }

    /// <summary>
    /// Shows a notification. <paramref name="onButton"/> runs (on a Windows thread) with the
    /// button's action. False when Windows notifications are off or failed.
    /// </summary>
    public bool Show(string title, string message, string? imagePath, IReadOnlyList<ToastButton> buttons,
        TimeSpan? expiresAfter, string attribution, Action<string> onButton)
    {
        if (_notifier is null) return false;
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(Xml(title, message, imagePath, buttons, attribution));
            var toast = new ToastNotification(xml);
            if (expiresAfter is { } after) toast.ExpirationTime = DateTimeOffset.Now + after;
            toast.Activated += (_, args) =>
            {
                if (args is ToastActivatedEventArgs { Arguments: { } a } && a.StartsWith("a:", StringComparison.Ordinal))
                {
                    try { onButton(a[2..]); }
                    catch (Exception ex) { Log.Error("Notifications: button handler failed", ex); }
                }
                Forget(toast);
            };
            toast.Dismissed += (_, _) => Forget(toast);
            toast.Failed += (_, e) =>
            {
                Log.Warn($"Notifications: Windows could not show '{title}' (0x{e.ErrorCode.HResult:X8})");
                Forget(toast);
            };
            lock (_gate)
            {
                _shown.Add(toast);
                if (_shown.Count > 20) _shown.RemoveAt(0);
            }
            _notifier.Show(toast);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Notifications: '{title}' could not be shown ({ex.Message})");
            return false;
        }
    }

    /// <summary>The notification's XML: title, text, image, attribution line and buttons.</summary>
    internal static string Xml(string title, string message, string? imagePath, IReadOnlyList<ToastButton> buttons, string attribution)
    {
        var x = new System.Text.StringBuilder("<toast><visual><binding template=\"ToastGeneric\">");
        if (title.Length > 0) x.Append("<text>").Append(SecurityElement.Escape(title)).Append("</text>");
        if (message.Length > 0) x.Append("<text>").Append(SecurityElement.Escape(message)).Append("</text>");
        if (imagePath is not null)
            x.Append("<image placement=\"hero\" src=\"").Append(SecurityElement.Escape(new Uri(imagePath).AbsoluteUri)).Append("\"/>");
        x.Append("<text placement=\"attribution\">").Append(SecurityElement.Escape(attribution)).Append("</text>");
        x.Append("</binding></visual>");
        if (buttons.Count > 0)
        {
            x.Append("<actions>");
            foreach (var b in buttons)
                x.Append("<action content=\"").Append(SecurityElement.Escape(b.Title))
                 .Append("\" arguments=\"a:").Append(SecurityElement.Escape(b.Action)).Append("\" activationType=\"foreground\"/>");
            x.Append("</actions>");
        }
        return x.Append("</toast>").ToString();
    }

    private void Forget(ToastNotification toast)
    {
        lock (_gate) _shown.Remove(toast);
    }

    /// <summary>A copy that is not installed has no shortcut with an app id: it names itself in the registry.</summary>
    private static string RegisterDevAppId()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{DevAppId}");
            key.SetValue("DisplayName", "Pulse (fejlesztői)");
        }
        catch (Exception ex) { Log.Warn($"Notifications: could not register the dev app id ({ex.Message})"); }
        return DevAppId;
    }
}
