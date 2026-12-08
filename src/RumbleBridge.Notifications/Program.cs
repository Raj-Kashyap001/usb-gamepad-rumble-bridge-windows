using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace RumbleBridge.Notifications;

/// <summary>
/// Tray notification agent (runs in the interactive user session, unlike
/// the bridge service in session 0). Accepts "connected" / "disconnected"
/// events from the bridge over the RumbleBridge.Notifications named pipe
/// and shows a Windows toast for each:
///
///   connected:     "Gamepad connected — Forwarding input as Xbox 360 Controller"
///   disconnected:  "Gamepad disconnected — Plug in again to reconnect"
///
/// Also shows a tray icon (right-click → Exit) so it's obvious it's
/// running. Logs to notifications.log beside the exe.
/// </summary>
internal static class Program
{
    private const string AppId = "RumbleBridge.AppId";
    private const string PipeName = "RumbleBridge.Notifications";

    [STAThread]
    private static void Main()
    {
        // Single instance.
        using var mutex = new Mutex(initiallyOwned: false, "Global\\RumbleBridge_Notifications");
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned) return;

        Log("agent starting");
        RegisterAppId();

        Application.EnableVisualStyles();
        var form = new AgentForm();
        // Pipe listener on a background thread; marshals toasts to the UI thread.
        var pipeThread = new Thread(() => PipeLoop(form)) { IsBackground = true, Name = "NotifyPipe" };
        pipeThread.Start();
        Application.Run(form);
        try { mutex.ReleaseMutex(); } catch { /* not owned */ }
        Log("agent exiting");
    }

    private static void PipeLoop(AgentForm form)
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                server.WaitForConnection();
                using var reader = new StreamReader(server, Encoding.UTF8);
                string? kind;
                while ((kind = reader.ReadLine()) != null)
                {
                    kind = kind.Trim();
                    var (title, body) = kind switch
                    {
                        "connected" => ("Gamepad connected",
                            "Forwarding input as Xbox 360 Controller (Player 1) — rumble on."),
                        "disconnected" => ("Gamepad disconnected",
                            "The gamepad has been disconnected."),
                        _ => (null, null),
                    };
                    if (title != null)
                    {
                        Log($"event={kind} -> toast: {title} / {body}");
                        form.ShowToastOnUiThread(title, body!);
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"pipe loop error: {ex.Message}");
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>Register this unpackaged app for toast notifications (HKCU, no admin needed).</summary>
    private static void RegisterAppId()
    {
        try
        {
            string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
            key.SetValue("DisplayName", "Rumble Bridge");
            key.SetValue("IconUri", exePath);
            key.SetValue("ShowInSettings", 0);
        }
        catch (Exception ex)
        {
            Log($"AppId registration failed: {ex.Message}");
        }
    }

    internal static void ShowToast(string title, string body)
    {
        // Gamepad app-logo image override next to the text (app.png beside the exe).
        string imageXml = "";
        try
        {
            string pngPath = Path.Combine(AppContext.BaseDirectory, "app.png");
            if (File.Exists(pngPath))
            {
                string uri = new Uri(pngPath).AbsoluteUri;
                imageXml = $"<image id=\"1\" placement=\"appLogoOverride\" src=\"{uri}\"/>";
            }
        }
        catch { /* icon is best-effort */ }

        string xmlText =
            "<toast><visual><binding template=\"ToastGeneric\">" +
            $"<text id=\"1\">{Escape(title)}</text><text id=\"2\">{Escape(body)}</text>" +
            $"{imageXml}" +
            "</binding></visual>" +
            "<audio src=\"ms-winsoundevent:Notification.Default\"/></toast>";
        var xml = new XmlDocument();
        xml.LoadXml(xmlText);
        var toast = new ToastNotification(xml);
        ToastNotificationManager.CreateToastNotifier(AppId).Show(toast);
    }

    private static string Escape(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    internal static void Log(string message)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "notifications.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\r\n");
        }
        catch { /* logging is best-effort */ }
    }
}

/// <summary>Hidden form hosting the tray icon and toast dispatch.</summary>
internal sealed class AgentForm : Form
{
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _keyTimer;
    private bool _lastRightAlt;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VkRMenu = 0xA5; // Right Alt — this pad has no Home/Guide button

    public AgentForm()
    {
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Opacity = 0;

        var menu = new ContextMenuStrip();
        var exitItem = new ToolStripMenuItem("Exit Rumble Bridge Notifications");
        exitItem.Click += (_, _) => Application.Exit();
        menu.Items.Add(exitItem);

        _tray = new NotifyIcon
        {
            Text = "Rumble Bridge — gamepad notifications",
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath)
                   ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) =>
            ShowBalloon("Rumble Bridge", "Connected pads appear here as Xbox 360 Controllers.");

        // Watch Right Alt (Guide button) in the user session and forward
        // transitions to the bridge service over the Guide pipe (the
        // service in session 0 cannot see keyboard input itself).
        _keyTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _keyTimer.Tick += (_, _) => PollRightAlt();
        _keyTimer.Start();
    }

    private void PollRightAlt()
    {
        bool now = (GetAsyncKeyState(VkRMenu) & 0x8000) != 0;
        if (now == _lastRightAlt) return;
        _lastRightAlt = now;
        Program.Log($"RightAlt (Guide) = {now}");
        try
        {
            using var pipe = new NamedPipeClientStream(".", "RumbleBridge.Guide", PipeDirection.Out);
            pipe.Connect(300);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            writer.WriteLine(now ? "1" : "0");
        }
        catch (Exception ex) { Program.Log($"guide send failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    public void ShowToastOnUiThread(string title, string body)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowToastOnUiThread(title, body));
            return;
        }
        try
        {
            Program.ShowToast(title, body);
        }
        catch (Exception ex)
        {
            Program.Log($"toast failed ({ex.Message}); falling back to balloon tip");
            ShowBalloon(title, body);
        }
    }

    private void ShowBalloon(string title, string body)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = body;
        _tray.BalloonTipIcon = ToolTipIcon.Info;
        _tray.ShowBalloonTip(4000);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tray?.Dispose();
        base.Dispose(disposing);
    }
}
