using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace RumbleBridge;

/// <summary>
/// Maps physical HID state onto a virtual Xbox 360 controller (XInput).
/// This is the Windows equivalent of mirroring capabilities into uinput on
/// Android: games see a standard Xbox pad (Player 1), so no per-game
/// DirectInput config / x360ce-style .ini is needed.
///
/// Mapping (PlayStation-style physical labels -> Xbox):
///   Cross (bottom)  -> A        Circle (right) -> B
///   Square (left)   -> X        Triangle (top) -> Y
///   L1/R1           -> Left/Right Shoulder
///   L2/R2 (digital) -> Left/Right Trigger (0 or 255)
///   Select/Start    -> Back/Start
///   L3/R3           -> Left/Right Thumb click
///   Hat             -> D-Pad
///   Axes X/Y        -> Left stick,  Z/Rz -> Right stick
/// </summary>
public static class XboxMapper
{
    // 8-bit HID axis (128 centre) -> 16-bit XInput thumb axis (-32768..32767).
    public static short AxisToThumb(byte v)
    {
        int centered = v - 128;                 // -128..127
        return (short)(centered * 257);         // scale to full 16-bit range
    }

    public static void Apply(IXbox360Controller pad, in GamepadState s)
    {
        pad.SetAxisValue(Xbox360Axis.LeftThumbX, AxisToThumb(s.X));
        pad.SetAxisValue(Xbox360Axis.LeftThumbY, AxisToThumbInverted(s.Y));
        pad.SetAxisValue(Xbox360Axis.RightThumbX, AxisToThumb(s.Z));
        pad.SetAxisValue(Xbox360Axis.RightThumbY, AxisToThumbInverted(s.Rz));

        pad.SetButtonState(Xbox360Button.A, s.BtnA);
        pad.SetButtonState(Xbox360Button.B, s.BtnB);
        pad.SetButtonState(Xbox360Button.X, s.BtnX);
        pad.SetButtonState(Xbox360Button.Y, s.BtnY);

        pad.SetButtonState(Xbox360Button.LeftShoulder, s.BtnL1);
        pad.SetButtonState(Xbox360Button.RightShoulder, s.BtnR1);

        pad.SetButtonState(Xbox360Button.Back, s.BtnSelect);
        pad.SetButtonState(Xbox360Button.Start, s.BtnStart);
        pad.SetButtonState(Xbox360Button.LeftThumb, s.BtnL3);
        pad.SetButtonState(Xbox360Button.RightThumb, s.BtnR3);

        pad.SetButtonState(Xbox360Button.Up, s.DPadUp);
        pad.SetButtonState(Xbox360Button.Down, s.DPadDown);
        pad.SetButtonState(Xbox360Button.Left, s.DPadLeft);
        pad.SetButtonState(Xbox360Button.Right, s.DPadRight);

        // Physical L2/R2 are digital buttons on this pad; emulate analog triggers as on/off.
        pad.SetSliderValue(Xbox360Slider.LeftTrigger, s.BtnL2 ? (byte)255 : (byte)0);
        pad.SetSliderValue(Xbox360Slider.RightTrigger, s.BtnR2 ? (byte)255 : (byte)0);

        pad.SubmitReport();
    }

    // HID Y grows downwards (128 centre, 0 = up on most descriptors);
    // XInput thumb Y grows upwards. Invert AFTER centring so 128 maps to
    // exactly 0 (inverting the raw byte first gives 127 -> -257 bias).
    public static short AxisToThumbInverted(byte v) => (short)(-(v - 128) * 257);
}
