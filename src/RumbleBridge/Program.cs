namespace RumbleBridge;

/// <summary>
/// Windows counterpart of the Android rumble_bridge main.c supervisor loop:
///
///   - single-instance lock (Mutex here, flock() on Android)
///   - poll for the physical pad every 500 ms while absent
///     (Android: inotify on /dev + /dev/input; Windows userspace has no
///      reliable plug event for HID, polling is the standard approach)
///   - when plugged: bridge physical -> virtual Xbox 360 + rumble back
///   - when unplugged: stop motors, tear down virtual pad, wait silently
///   - on Ctrl+C / service stop: stop motors and exit cleanly
///
/// Runs either interactively (console, for testing) or as a Windows
/// Service (`--service`, or automatically when started by the Service
/// Control Manager) — the service is the installed default: no window,
/// starts at boot.
/// </summary>
internal static class Program
{
    private const ushort DefaultVid = 0x0810;
    private const ushort DefaultPid = 0x0001;

    private static volatile bool _running = true;
    private static BridgeSession? _currentSession;
    private static readonly object _sessionLock = new();

    internal static void RequestStop()
    {
        _running = false;
        lock (_sessionLock) _currentSession?.Stop();
    }

    private static void OnSignal(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        RequestStop();
    }

    private static int Main(string[] args)
    {
        ushort vid = DefaultVid, pid = DefaultPid;
        bool verbose = false, dumpRaw = false, testRumble = false, listOnly = false, serviceMode = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--vid" when i + 1 < args.Length:
                    vid = ushort.Parse(args[++i], System.Globalization.NumberStyles.HexNumber); break;
                case "--pid" when i + 1 < args.Length:
                    pid = ushort.Parse(args[++i], System.Globalization.NumberStyles.HexNumber); break;
                case "-v" or "--verbose": verbose = true; break;
                case "--dump-raw": dumpRaw = true; verbose = true; break;
                case "--test-rumble": testRumble = true; break;
                case "--list": listOnly = true; break;
                case "--service": serviceMode = true; break;
                case "-h" or "--help":
                    Console.WriteLine(
                        "Usage: RumbleBridge [options]\n" +
                        "  --vid <hex>      Physical USB VID (default: 0810)\n" +
                        "  --pid <hex>      Physical USB PID (default: 0001)\n" +
                        "  --dump-raw       Print raw HID reports + decoded state (mapping calibration)\n" +
                        "  --test-rumble    Rumble strong 1s, weak 1s, both 1s, then stop; exit\n" +
                        "  --list           List matching HID devices and exit\n" +
                        "  --service        Run as Windows Service (auto when started by SCM)\n" +
                        "  -v, --verbose    Log rumble packets and submit errors\n" +
                        "  -h, --help       Show this help\n\n" +
                        "Installed form is a Windows Service (no window, auto-start at boot):\n" +
                        "plug the pad in at any time and it automatically appears as an\n" +
                        "Xbox 360 controller with rumble. Run Install.ps1 to set that up.\n" +
                        "Running interactively here is for testing only.");
                    return 0;
                default:
                    Console.Error.WriteLine($"rumble_bridge: unknown option {args[i]} (try --help)");
                    return 2;
            }
        }

        if (listOnly)
        {
            var probe = new HidGamepad(vid, pid);
            var dev = probe.Find();
            if (dev == null)
            {
                Console.WriteLine($"No HID device {vid:X4}:{pid:X4} found. Is the pad plugged in?");
                return 1;
            }
            Console.WriteLine($"Found: {dev.ProductName}");
            Console.WriteLine($"  VID={dev.VendorID:X4} PID={dev.ProductID:X4} in={dev.GetMaxInputReportLength()} out={dev.GetMaxOutputReportLength()}");
            Console.WriteLine($"  path={dev.DevicePath}");
            return 0;
        }

        if (testRumble)
            return TestRumble(vid, pid);

        if (serviceMode || !Environment.UserInteractive)
        {
            using var service = new BridgeService(vid, pid, verbose, dumpRaw);
            System.ServiceProcess.ServiceBase.Run(service);
            return 0;
        }

        Console.CancelKeyPress += OnSignal;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RequestStop();
        // Ctrl+Break / SIGTERM arrive via ProcessExit on modern .NET for console apps.

        return RunSupervisor(vid, pid, verbose, dumpRaw);
    }

    /// <summary>Supervisor loop shared by console and service modes.</summary>
    internal static int RunSupervisor(ushort vid, ushort pid, bool verbose, bool dumpRaw)
    {
        _running = true;

        // Single-instance lock (Mutex equivalent of Android flock lockfile).
        // Global namespace so console and service instances exclude each other.
        using var mutex = new Mutex(initiallyOwned: false, "Global\\RumbleBridge_0810_0001");
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            Console.Error.WriteLine("rumble_bridge: another instance is already running.");
            return 1;
        }

        // Right-Alt-as-Guide feed from the notification agent (session 0
        // service cannot see keyboard input itself).
        GuideInput.StartServer();

        bool loggedWaiting = false;
        while (_running)
        {
            var pad = new HidGamepad(vid, pid);
            var found = pad.Find();
            if (found == null)
            {
                if (!loggedWaiting && _running)
                {
                    Console.Error.WriteLine($"rumble_bridge: waiting for USB gamepad {vid:X4}:{pid:X4}...");
                    loggedWaiting = true;
                }
                // Poll; also wakes promptly on shutdown via the wait handle timeout loop.
                for (int i = 0; i < 5 && _running; i++)
                    Thread.Sleep(100);
                pad.Dispose();
                continue;
            }

            loggedWaiting = false;
            var session = new BridgeSession(pad, verbose, dumpRaw);
            lock (_sessionLock) _currentSession = session;

            if (session.Open())
            {
                NotificationClient.Send("connected");
                session.Run();
                bool wasDisconnect = session.Disconnected;
                session.Dispose();
                lock (_sessionLock) _currentSession = null;
                if (wasDisconnect && _running)
                {
                    Console.Error.WriteLine("rumble_bridge: physical gamepad disconnected");
                    NotificationClient.Send("disconnected");
                }
            }
            else
            {
                // Device seen but not ready yet (still enumerating) or ViGEmBus
                // missing. Back off briefly instead of busy-looping; if ViGEmBus
                // is missing the message above repeats every few seconds.
                session.Dispose();
                lock (_sessionLock) _currentSession = null;
                for (int i = 0; i < 20 && _running; i++)
                    Thread.Sleep(100);
            }
        }

        Console.Error.WriteLine("rumble_bridge: exiting cleanly");
        try { mutex.ReleaseMutex(); } catch { /* not owned */ }
        return 0;
    }

    private static int TestRumble(ushort vid, ushort pid)
    {
        var pad = new HidGamepad(vid, pid);
        if (!pad.Open(out string status))
        {
            Console.Error.WriteLine($"rumble_bridge: {status}");
            return 1;
        }
        Console.WriteLine($"rumble_bridge: connected: {status}");
        var ff = new FfEngine(pad, verbose: true);

        void Step(string label, byte strong, byte weak)
        {
            Console.WriteLine($"rumble_bridge: {label} (strong=0x{strong:X2} weak=0x{weak:X2})");
            ff.SetRumble8(strong, weak);
            Thread.Sleep(1000);
        }

        Step("strong motor", 0xFF, 0x00);
        Step("weak motor", 0x00, 0xFF);
        Step("both motors", 0xFF, 0xFF);
        Step("ramp pattern 0x80/0x40", 0x80, 0x40);
        ff.StopAll();
        Console.WriteLine("rumble_bridge: stop sent (01 00 00 00 00)");
        pad.Dispose();
        return 0;
    }
}
