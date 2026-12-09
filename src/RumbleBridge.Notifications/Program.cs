using System.IO.Pipes;
using System.Runtime.InteropServices;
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
///   disconnected:  "Gamepad disconnected — The gamepad has been disconnected."
///
/// Also shows a tray icon (right-click → Exit) so it's obvious it's
/// running. Logs to notifications.log beside the exe.
///
/// IMPORTANT: this app is tray-only. It uses <see cref="ApplicationContext"/>
/// and creates NO Form — a hidden Form is still a visible top-level window
/// (opacity 0) and shows up as a blank entry in Alt-Tab.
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
        EnsureStartMenuShortcut();

        Application.EnableVisualStyles();
        var context = new AgentContext();
        // Pipe listener on a background thread; marshals toasts to the UI thread.
        var pipeThread = new Thread(() => PipeLoop(context)) { IsBackground = true, Name = "NotifyPipe" };
        pipeThread.Start();
        Application.Run(context);
        try { mutex.ReleaseMutex(); } catch { /* not owned */ }
        Log("agent exiting");
    }

    private static void PipeLoop(AgentContext context)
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
                        context.ShowToastOnUiThread(title, body!);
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
            // IconUri must point at the .ico FILE (verified live: pointing
            // it at the .exe left the toast header icon blank). The .ico is
            // copied beside the exe by the project (None app.ico).
            string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            string iconUri = File.Exists(icoPath) ? icoPath : exePath;
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
            key.SetValue("DisplayName", "Rumble Bridge");
            key.SetValue("IconUri", iconUri);
            key.SetValue("ShowInSettings", 0);
        }
        catch (Exception ex)
        {
            Log($"AppId registration failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Per Microsoft Learn ("How to enable desktop toast notifications
    /// through an AppUserModelID"): Windows resolves a desktop toast's
    /// display name and icon from a Start Menu shortcut carrying
    /// System.AppUserModel.ID. Create/refresh that shortcut every start
    /// (self-healing if the folder moved); the target exe's embedded icon
    /// (green Xbox controller) becomes the toast header icon.
    /// Local file:// &lt;image&gt; payloads (appLogoOverride/hero) do not
    /// render on current Windows builds — verified empirically — so the
    /// toast XML deliberately carries no &lt;image&gt; elements.
    /// </summary>
    private static void EnsureStartMenuShortcut()
    {
        IShellLinkW? shellLink = null;
        var propVar = new PROPVARIANT { vt = 31 }; // VT_LPWSTR
        try
        {
            string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            string programsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs");
            Directory.CreateDirectory(programsDir);
            string shortcutPath = Path.Combine(programsDir, "Rumble Bridge.lnk");

            shellLink = (IShellLinkW)new ShellLink();
            shellLink.SetPath(exePath);
            shellLink.SetArguments("");
            shellLink.SetDescription("Rumble Bridge");
            shellLink.SetWorkingDirectory(AppContext.BaseDirectory);
            shellLink.SetIconLocation(exePath, 0);

            var propStore = (IPropertyStore)shellLink;
            propVar.pwszVal = Marshal.StringToCoTaskMemUni(AppId);
            propStore.SetValue(ref PKEY_AppUserModel_ID, ref propVar);
            propStore.Commit(); // must commit BEFORE Save so the property is on disk

            var persist = (IPersistFile)shellLink;
            persist.Save(shortcutPath, true);
            Log($"shortcut ensured: {shortcutPath}");
        }
        catch (Exception ex)
        {
            Log($"shortcut create failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            PropVariantClear(ref propVar);
            if (shellLink != null) Marshal.ReleaseComObject(shellLink);
        }
    }

    private static PROPERTYKEY PKEY_AppUserModel_ID = new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 5,
    };

    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    internal static void ShowToast(string title, string body)
    {
        // No <image> elements: file:// toast images (appLogoOverride/hero)
        // do not render on current Windows builds (verified with live
        // screenshots — the slot renders blank). The Xbox icon shown in
        // the toast comes from the app identity instead: the Start Menu
        // shortcut with our AUMID (EnsureStartMenuShortcut, per Microsoft
        // Learn) whose target exe carries the embedded Xbox icon.
        string xmlText =
            "<toast><visual><binding template=\"ToastGeneric\">" +
            $"<text id=\"1\">{Escape(title)}</text><text id=\"2\">{Escape(body)}</text>" +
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

/// <summary>
/// Tray-only application context: owns the NotifyIcon and the Right-Alt
/// poll timer, but creates no Form and therefore no Alt-Tab window.
/// </summary>
internal sealed class AgentContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _keyTimer;
    private readonly SynchronizationContext? _uiContext;
    private bool _lastRightAlt;
    private bool _disposed;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VkRMenu = 0xA5; // Right Alt — this pad has no Home/Guide button

    public AgentContext()
    {
        // Captured on the UI thread so pipe-thread events can be posted here.
        _uiContext = SynchronizationContext.Current;

        var menu = new ContextMenuStrip();
        var exitItem = new ToolStripMenuItem("Exit Rumble Bridge Notifications");
        exitItem.Click += (_, _) => ExitThread();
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
        if (_uiContext != null)
        {
            _uiContext.Post(_ => ShowToastCore(title, body), null);
        }
        else
        {
            ShowToastCore(title, body);
        }
    }

    private void ShowToastCore(string title, string body)
    {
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
        if (!_disposed)
        {
            _disposed = true;
            if (disposing)
            {
                try { _keyTimer?.Stop(); _keyTimer?.Dispose(); } catch { /* ignore */ }
                try { _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose(); } catch { /* ignore */ }
            }
        }
        base.Dispose(disposing);
    }
}

// --- COM interop for shortcut creation (Microsoft Learn desktop-toast sample) ---

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct PROPVARIANT
{
    public ushort vt;
    public ushort wReserved1;
    public ushort wReserved2;
    public ushort wReserved3;
    public IntPtr pwszVal;
}

[System.Runtime.InteropServices.ComImport]
[System.Runtime.InteropServices.Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out uint count);
    void GetAt(uint i, out PROPERTYKEY pkey);
    void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
    void Commit();
}

[System.Runtime.InteropServices.ComImport]
[System.Runtime.InteropServices.Guid("000214F9-0000-0000-C000-000000000046")]
[System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    void GetPath([System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
    void SetDescription([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
    void SetWorkingDirectory([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
    void SetArguments([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
    void SetIconLocation([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
    int Resolve(IntPtr hwnd, uint flags);
    void SetPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszFile);
}

[System.Runtime.InteropServices.ComImport]
[System.Runtime.InteropServices.Guid("0000010B-0000-0000-C000-000000000046")]
[System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFile
{
    void GetClassID(out Guid pClassID);
    [System.Runtime.InteropServices.PreserveSig] int IsDirty();
    void Load([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    void Save([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszFileName, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted(IntPtr pstm);
    void GetCurFile(IntPtr ppszFileName);
}

[System.Runtime.InteropServices.ComImport]
[System.Runtime.InteropServices.Guid("00021401-0000-0000-C000-000000000046")]
internal class ShellLink
{
}
