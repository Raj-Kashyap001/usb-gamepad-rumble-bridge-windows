using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;

namespace RumbleBridge;

/// <summary>
/// One physical-pad session: open HID, create ONE virtual Xbox 360 pad,
/// forward input physical->virtual and rumble virtual->physical until the
/// pad is unplugged or the process is asked to stop.
///
/// Windows has no uinput-style "grab + hide the physical node" in userspace
/// (that would need a signed kernel filter driver). XInput games always
/// prefer the Xbox pad, so the virtual controller becomes Player 1 and the
/// physical DirectInput pad is simply ignored by those games. DirectInput-
/// only games will see both devices — see README "Known limitations".
/// </summary>
public sealed class BridgeSession : IDisposable
{
    private readonly HidGamepad _pad;
    private readonly FfEngine _ff;
    private readonly bool _verbose;
    private readonly bool _dumpRaw;
    private ViGEmClient? _client;
    private IXbox360Controller? _virtualPad;
    private volatile bool _running;
    public bool Disconnected { get; private set; }

    public BridgeSession(HidGamepad pad, bool verbose, bool dumpRaw)
    {
        _pad = pad;
        _ff = new FfEngine(pad, verbose);
        _verbose = verbose;
        _dumpRaw = dumpRaw;
    }

    public bool Open()
    {
        if (!_pad.Open(out string status))
        {
            Console.Error.WriteLine($"rumble_bridge: {status}");
            return false;
        }
        Console.Error.WriteLine($"rumble_bridge: physical pad: {status}");

        try
        {
            _client = new ViGEmClient();
            _virtualPad = _client.CreateXbox360Controller();
            _virtualPad.AutoSubmitReport = false;

            // Rumble path: game (XInput) -> ViGEm feedback -> FfEngine -> HID packet.
            _virtualPad.FeedbackReceived += (_, e) =>
            {
                _ff.OnXboxFeedback(e.LargeMotor, e.SmallMotor);
            };

            _virtualPad.Connect();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException
                                   || ex.GetType().Name.Contains("Vigem"))
        {
            Console.Error.WriteLine(
                "rumble_bridge: ViGEmBus is not available. Install the ViGEmBus driver " +
                "(packaging\\install.ps1 does this automatically), reboot if prompted, and retry.");
            Console.Error.WriteLine($"rumble_bridge: {ex.GetType().Name}: {ex.Message}");
            _pad.Close();
            return false;
        }

        Console.Error.WriteLine("rumble_bridge: virtual Xbox 360 controller connected (Player 1)");
        return true;
    }

    public void Run()
    {
        if (_virtualPad == null) return;
        _running = true;

        byte[] buffer = new byte[64];
        GamepadState last = default;
        bool haveLast = false;
        string lastDump = "";

        while (_running)
        {
            if (!_pad.ReadReport(buffer, out int n))
            {
                Disconnected = true;
                break;
            }
            if (n == 0) continue;

            if (_dumpRaw)
            {
                string hex = Convert.ToHexString(buffer.AsSpan(0, n));
                if (hex != lastDump)
                {
                    lastDump = hex;
                    Console.Error.WriteLine($"raw [{n}] {hex}");
                    if (GamepadState.TryParse(buffer.AsSpan(0, n), out var ds))
                        Console.Error.WriteLine($"    {ds}");
                }
            }

            if (!GamepadState.TryParse(buffer.AsSpan(0, n), out var state))
                continue;

            // Submit on change only for buttons would miss stick drift; submit
            // every report (HID pads poll at ~125 Hz, ViGEm handles this fine).
            // Axes are always forwarded; identical input reports are cheap.
            try
            {
                XboxMapper.Apply(_virtualPad, state);
            }
            catch (Exception ex)
            {
                if (_verbose) Console.Error.WriteLine($"rumble_bridge: virtual submit failed: {ex.Message}");
                Disconnected = true;
                break;
            }

            last = state;
            haveLast = true;
        }

        _ = haveLast;
        _ = last;
    }

    public void Stop()
    {
        _running = false;
        _ff.StopAll();
    }

    public void Dispose()
    {
        Stop();
        try { _virtualPad?.Disconnect(); } catch { /* ignore */ }
        try { _client?.Dispose(); } catch { /* ignore */ }
        _virtualPad = null;
        _client = null;
        _pad.Close();
    }
}
