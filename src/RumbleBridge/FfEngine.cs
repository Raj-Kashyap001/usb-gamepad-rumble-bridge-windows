namespace RumbleBridge;

/// <summary>
/// Windows counterpart of Android ff_engine.c.
///
/// Android receives EV_FF effects (16 slots, per-motor max() combine) and
/// writes them to hidraw. On Windows the virtual Xbox 360 pad created by
/// ViGEmBus already aggregates effects per-game and delivers ONE feedback
/// value per motor change: LargeMotor (strong) + SmallMotor (weak), each
/// 0..255. So the Windows engine only needs the same final stage as Android:
///
///   scale:  magnitude16 >> 8, clamped to >= 1 if non-zero  (Android: mag>>8)
///   write:  01 00 00 SS WW                                  (identical packet)
///   dedup:  suppress duplicate (strong, weak) writes
///   stop:   01 00 00 00 00 on stop / erase / disconnect / shutdown
///
/// XInput/ViGEm motor values are already 8-bit, so >>8 is a no-op here;
/// ScaleMagnitude() is kept for parity and for the --test-rumble path.
/// </summary>
public sealed class FfEngine
{
    private readonly HidGamepad _pad;
    private readonly bool _verbose;
    private readonly object _lock = new();
    private int _lastStrong = -1;
    private int _lastWeak = -1;
    private bool _hidDead;

    public bool HidDead { get { lock (_lock) return _hidDead; } }

    public FfEngine(HidGamepad pad, bool verbose)
    {
        _pad = pad;
        _verbose = verbose;
    }

    public static byte ScaleMagnitude(ushort mag16)
    {
        if (mag16 == 0) return 0;
        byte scaled = (byte)(mag16 >> 8);
        return scaled == 0 ? (byte)1 : scaled;
    }

    /// <summary>Called from ViGEm FeedbackReceived (ViGEm callback thread).</summary>
    public void OnXboxFeedback(byte largeMotor, byte smallMotor)
    {
        WriteMotors(largeMotor, smallMotor, force: false);
    }

    /// <summary>Direct test path (--test-rumble): 16-bit magnitudes like Android EV_FF.</summary>
    public void SetRumble16(ushort strong16, ushort weak16)
    {
        WriteMotors(ScaleMagnitude(strong16), ScaleMagnitude(weak16), force: false);
    }

    public void SetRumble8(byte strong, byte weak) => WriteMotors(strong, weak, force: false);

    private void WriteMotors(byte strong, byte weak, bool force)
    {
        lock (_lock)
        {
            if (_hidDead) return;
            if (!force && _lastStrong == strong && _lastWeak == weak) return;

            bool ok = _pad.WriteRumble(strong, weak);
            if (!ok)
            {
                // Write failure on a disconnecting device: mark dead so the
                // supervisor tears the session down and re-bridges on replug,
                // exactly like hid_dead in ff_engine.c.
                _hidDead = true;
                return;
            }

            _lastStrong = strong;
            _lastWeak = weak;
            if (_verbose)
                Console.Error.WriteLine($"rumble_bridge: hid <= 01 00 00 {strong:x2} {weak:x2}");
        }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            _lastStrong = -1;
            _lastWeak = -1;
            if (!_hidDead)
            {
                try { _pad.WriteRumble(0, 0); } catch { /* device gone */ }
            }
            _lastStrong = 0;
            _lastWeak = 0;
        }
    }

    public void MarkDead()
    {
        lock (_lock) _hidDead = true;
    }
}
