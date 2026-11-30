using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MeetScope;

public enum ToastLevel { Info, Success, Warning, Error }

/// <summary>
/// Native Windows toasts with a category icon (info / success / warning / error).
/// Registers MeetScope's app identity under HKCU so Windows shows "MeetScope" as the sender.
/// Falls back to a tray balloon if toasts are unavailable.
/// </summary>
sealed class Toasts
{
    const string Aumid = "Quadrafort.MeetScope";
    readonly NotifyIcon _fallback;
    readonly Action<string?> _onClick;
    readonly string _iconDir = Path.Combine(Log.AppLogDir, "toast");
    ToastNotifier? _notifier;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    public Toasts(NotifyIcon fallback, Action<string?> onClick)
    {
        _fallback = fallback;
        _onClick = onClick;
        try
        {
            Directory.CreateDirectory(_iconDir);
            foreach (var n in new[] { "meetscope.png", "toast-info.png", "toast-success.png", "toast-warning.png", "toast-error.png" })
            {
                File.WriteAllBytes(Path.Combine(_iconDir, n), Assets.Bytes(n));
                PngMeta.Stamp(Path.Combine(_iconDir, n));
            }

            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Aumid}"))
            {
                key.SetValue("DisplayName", "MeetScope");
                key.SetValue("IconUri", Path.Combine(_iconDir, "meetscope.png"));
            }
            SetCurrentProcessExplicitAppUserModelID(Aumid);
            _notifier = ToastNotificationManager.CreateToastNotifier(Aumid);
        }
        catch (Exception ex)
        {
            Log.Write($"Windows toasts unavailable, using tray balloons: {ex.Message}");
            _notifier = null;
        }
    }

    public void Show(ToastLevel level, string title, string text, string? clickOpens)
    {
        Log.Write($"Toast [{level}] {title}: {text.Replace('\n', ' ')}");
        if (_notifier != null)
        {
            try
            {
                var icon = new Uri(Path.Combine(_iconDir, $"toast-{level.ToString().ToLowerInvariant()}.png")).AbsoluteUri;
                var lines = string.Join("", text.Split('\n').Select(l => $"<text>{SecurityElement.Escape(l)}</text>"));
                var xml = new XmlDocument();
                xml.LoadXml(
                    $"<toast><visual><binding template=\"ToastGeneric\">" +
                    $"<text>{SecurityElement.Escape(title)}</text>{lines}" +
                    $"<image placement=\"appLogoOverride\" src=\"{icon}\"/>" +
                    $"</binding></visual>" +
                    (level == ToastLevel.Info ? "<audio silent=\"true\"/>" : "") +
                    "</toast>");
                var toast = new ToastNotification(xml)
                {
                    Tag = Guid.NewGuid().ToString("N")[..16],
                    ExpirationTime = DateTimeOffset.Now.AddMinutes(level is ToastLevel.Error or ToastLevel.Warning ? 60 : 10),
                };
                toast.Activated += (_, _) => _onClick(clickOpens);
                _notifier.Show(toast);
                return;
            }
            catch (Exception ex) { Log.Write($"Toast failed, using balloon: {ex.Message}"); }
        }
        _onClick(null);
        var tip = level switch
        {
            ToastLevel.Warning => ToolTipIcon.Warning,
            ToastLevel.Error => ToolTipIcon.Error,
            _ => ToolTipIcon.Info,
        };
        _fallback.ShowBalloonTip(5000, title, text, tip);
        _balloonTarget = clickOpens;
    }

    string? _balloonTarget;
    public string? BalloonTarget => _balloonTarget;
}
