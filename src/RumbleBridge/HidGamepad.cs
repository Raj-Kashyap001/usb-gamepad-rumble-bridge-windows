using HidSharp;

namespace RumbleBridge;

/// <summary>
/// One decoded input report from the physical generic USB gamepad
/// (default VID 0810 / PID 0001, same hardware as the Android bridge).
///
/// Raw HID input report observed on Windows (8 bytes, first byte = Report ID):
///   [0]    Report ID = 0x01
///   [1]    X axis      (0..255, 128 = centre)   <- RIGHT stick horizontal
///   [2]    Y axis      (0..255, 128 = centre)   <- RIGHT stick vertical (0=up)
///   [3]    Z axis      (0..255, 128 = centre)   <- LEFT stick horizontal
///   [4]    Rz axis     (0..255, 128 = centre)   <- LEFT stick vertical (0=up)
///          (stick order verified by live --dump-raw capture)
///   [5]    Hat/D-Pad in low nibble (0..7 = direction, 15 = neutral),
///          then 12 buttons packed LSB-first across the rest of byte 5
///          and byte 6 (Button1 = bit4 of byte5 ... Button12 = bit7 of byte6)
///   [7]    Padding / vendor bits (0 at idle)
///
/// Button usage order is the AOSP keylayout order for this exact device
/// (Vendor_0810_Product_0001.kl, the file the Android bridge loads):
///   1 Triangle, 2 Circle, 3 Cross, 4 Square,
///   5 L2, 6 R2, 7 L1, 8 R1, 9 Select, 10 Start, 11 L3, 12 R3
/// It is centralised in MapButtons() on purpose: run with --dump-raw, press
/// each button, and adjust there if your clone differs
/// (some 0810:0001 variants swap L1/L2 ordering).
/// </summary>
public struct GamepadState
{
    public byte X, Y, Z, Rz;
    public byte Hat;          // raw low nibble of byte 5, 15 = neutral
    public byte ButtonsByte5; // high nibble of byte 5
    public byte Buttons6;     // byte 6
    public byte Buttons7;     // byte 7

    // Face buttons (PlayStation-style labels on the physical pad)
    public bool BtnA;     // Circle   -> Xbox B
    public bool BtnB;     // Cross    -> Xbox A
    public bool BtnX;     // Triangle -> Xbox Y
    public bool BtnY;     // Square   -> Xbox X
    public bool BtnL1;    // -> Xbox LeftShoulder
    public bool BtnR1;    // -> Xbox RightShoulder
    public bool BtnL2;    // -> Xbox LeftTrigger (digital -> full)
    public bool BtnR2;    // -> Xbox RightTrigger (digital -> full)
    public bool BtnSelect;
    public bool BtnStart;
    public bool BtnL3;
    public bool BtnR3;

    public bool DPadUp, DPadDown, DPadLeft, DPadRight;

    public static bool TryParse(ReadOnlySpan<byte> raw, out GamepadState s)
    {
        s = default;
        // hidapi/HidSharp may or may not include the Report ID byte depending
        // on the device; handle both 7-byte (no ID) and 8-byte (ID=1) reports.
        int off = (raw.Length >= 8 && raw[0] == 0x01) ? 1 : 0;
        if (raw.Length - off < 7)
            return false;

        s.X = raw[off + 0];
        s.Y = raw[off + 1];
        s.Z = raw[off + 2];
        s.Rz = raw[off + 3];
        s.ButtonsByte5 = raw[off + 4];
        s.Buttons6 = raw[off + 5];
        s.Buttons7 = raw[off + 6];
        s.Hat = (byte)(s.ButtonsByte5 & 0x0F);

        // Hat encoding (clockwise from Up): 0=U 1=UR 2=R 3=DR 4=D 5=DL 6=L 7=UL, 15=neutral.
        // Some units put the hat in byte 6 instead; --dump-raw shows this immediately.
        s.DPadUp = s.Hat is 0 or 1 or 7;
        s.DPadDown = s.Hat is 3 or 4 or 5;
        s.DPadLeft = s.Hat is 5 or 6 or 7;
        s.DPadRight = s.Hat is 1 or 2 or 3;

        MapButtons(ref s);
        return true;
    }

    private static void MapButtons(ref GamepadState s)
    {
        // 12 buttons packed LSB-first immediately after the 4-bit hat:
        //   byte5 bits 4..7 = Button1..4, byte6 bits 0..7 = Button5..12.
        // AOSP Vendor_0810_Product_0001.kl usage order:
        //   1 Triangle, 2 Circle, 3 Cross, 4 Square,
        //   5 L2, 6 R2, 7 L1, 8 R1, 9 Select, 10 Start, 11 L3, 12 R3
        // TODO-VERIFY against --dump-raw output for your unit (some
        // 0810:0001 clones interleave L1/L2 differently).
        bool b1 = (s.ButtonsByte5 & 0x10) != 0; // Triangle -> Xbox Y
        bool b2 = (s.ButtonsByte5 & 0x20) != 0; // Circle   -> Xbox B
        bool b3 = (s.ButtonsByte5 & 0x40) != 0; // Cross    -> Xbox A
        bool b4 = (s.ButtonsByte5 & 0x80) != 0; // Square   -> Xbox X

        s.BtnL2 = (s.Buttons6 & 0x01) != 0;     // Button5
        s.BtnR2 = (s.Buttons6 & 0x02) != 0;     // Button6
        s.BtnL1 = (s.Buttons6 & 0x04) != 0;     // Button7
        s.BtnR1 = (s.Buttons6 & 0x08) != 0;     // Button8
        s.BtnSelect = (s.Buttons6 & 0x10) != 0; // Button9
        s.BtnStart = (s.Buttons6 & 0x20) != 0;  // Button10
        s.BtnL3 = (s.Buttons6 & 0x40) != 0;     // Button11
        s.BtnR3 = (s.Buttons6 & 0x80) != 0;     // Button12

        s.BtnY = b1;
        s.BtnB = b2;
        s.BtnA = b3;
        s.BtnX = b4;
    }

    public override string ToString() =>
        $"X={X} Y={Y} Z={Z} Rz={Rz} Hat={Hat} B5={ButtonsByte5:X2} B6={Buttons6:X2} B7={Buttons7:X2}" +
        $" A={BtnA} B={BtnB} X={BtnX} Y={BtnY} L1={BtnL1} R1={BtnR1} L2={BtnL2} R2={BtnR2} Sel={BtnSelect} Start={BtnStart}";
}

/// <summary>
/// Physical device access via HidSharp. Mirrors device_discovery.c on Android:
/// find by VID/PID, open exclusively for read+write (write = rumble output
/// report, read = input reports).
/// </summary>
public sealed class HidGamepad : IDisposable
{
    private readonly object _writeLock = new();
    private HidDevice? _device;
    private HidStream? _stream;

    public ushort Vid { get; }
    public ushort Pid { get; }
    public bool IsOpen => _stream != null;
    public string DeviceName => _device?.GetMaxInputReportLength().ToString() ?? _device?.ProductName ?? "USB Gamepad";

    public HidGamepad(ushort vid, ushort pid) { Vid = vid; Pid = pid; }

    public HidDevice? Find()
    {
        var devs = DeviceList.Local.GetHidDevices(Vid, Pid).ToList();
        // Prefer the actual joystick (UsagePage 0x01 / Usage 0x04).
        return devs.FirstOrDefault(d => d.GetMaxInputReportLength() >= 7)
               ?? devs.FirstOrDefault();
    }

    public bool Open(out string status)
    {
        var dev = Find();
        if (dev == null) { status = "not found"; return false; }
        try
        {
            _device = dev;
            _stream = dev.Open();
            // Short read timeout so the session loop wakes ~10x/sec even
            // when the pad is idle — needed to poll the Guide (Right Alt)
            // state supplied by the notification agent.
            try { _stream.ReadTimeout = 100; } catch { /* timeout support is best-effort */ }
            status = $"{dev.ProductName} (in={dev.GetMaxInputReportLength()} out={dev.GetMaxOutputReportLength()}) path={dev.DevicePath}";
            return true;
        }
        catch (Exception ex)
        {
            status = $"open failed: {ex.Message}";
            Close();
            return false;
        }
    }

    /// <summary>
    /// Read one input report with a short timeout (see Open).
    /// Returns false only on disconnect/error; a timeout returns true
    /// with bytesRead == 0 so callers can tick (e.g. poll Guide state).
    /// </summary>
    public bool ReadReport(Span<byte> buffer, out int bytesRead)
    {
        bytesRead = 0;
        if (_stream == null) return false;
        try
        {
            bytesRead = _stream.Read(buffer);
            return true;
        }
        catch (TimeoutException)
        {
            bytesRead = 0;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Write the 5-byte HID output report understood by this hardware —
    /// byte-for-byte the same packet as Android hidraw:
    ///   01 00 00 SS WW   (SS = strong/large motor, WW = weak/small motor)
    /// </summary>
    public bool WriteRumble(byte strong, byte weak)
    {
        lock (_writeLock)
        {
            if (_stream == null) return false;
            try
            {
                // HidSharp output reports include the Report ID slot when the
                // device has numbered reports; the buffer is sized by the
                // device, so write exactly the 5-byte packet the firmware expects.
                byte[] report = { 0x01, 0x00, 0x00, strong, weak };
                _stream.Write(report);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public void Close()
    {
        try { _stream?.Dispose(); } catch { /* ignore */ }
        _stream = null;
        _device = null;
    }

    public void Dispose() => Close();
}
