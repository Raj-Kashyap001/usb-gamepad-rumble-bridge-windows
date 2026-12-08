using System.ServiceProcess;

namespace RumbleBridge;

/// <summary>
/// Windows Service host for the bridge. This is the installed default:
/// no console window ever (a Scheduled Task + PowerShell wrapper showed
/// a terminal window at logon), starts automatically at boot, and stops
/// cleanly with the service. Logs go to rumble-bridge.log beside the exe
/// because a service has no console.
/// </summary>
internal sealed class BridgeService : ServiceBase
{
    private readonly ushort _vid;
    private readonly ushort _pid;
    private readonly bool _verbose;
    private readonly bool _dumpRaw;
    private Thread? _thread;
    private StreamWriter? _logWriter;

    public BridgeService(ushort vid, ushort pid, bool verbose, bool dumpRaw)
    {
        _vid = vid;
        _pid = pid;
        _verbose = verbose;
        _dumpRaw = dumpRaw;
        ServiceName = "RumbleBridge";
        CanStop = true;
        CanShutdown = true;
        CanPauseAndContinue = false;
    }

    protected override void OnStart(string[] args)
    {
        // Redirect console output (we have none as a service) to the log file.
        try
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, "rumble-bridge.log");
            _logWriter = new StreamWriter(
                new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                System.Text.Encoding.UTF8) { AutoFlush = true };
            Console.SetError(_logWriter);
            Console.SetOut(_logWriter);
            Console.Error.WriteLine(
                $"rumble_bridge: service starting ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
        }
        catch { /* logging is best-effort; bridging must not fail because of it */ }

        _thread = new Thread(() => Program.RunSupervisor(_vid, _pid, _verbose, _dumpRaw))
        {
            IsBackground = true,
            Name = "BridgeSupervisor",
        };
        _thread.Start();
    }

    protected override void OnStop()
    {
        Program.RequestStop();
        try { _thread?.Join(TimeSpan.FromSeconds(10)); } catch { /* force-killed by SCM after timeout */ }
        try { Console.Error.WriteLine("rumble_bridge: service stopped"); } catch { /* ignore */ }
        try { _logWriter?.Flush(); _logWriter?.Dispose(); } catch { /* ignore */ }
    }

    protected override void OnShutdown() => OnStop();
}
