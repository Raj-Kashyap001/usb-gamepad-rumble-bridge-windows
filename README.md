# Windows USB Gamepad Rumble Bridge (`RumbleBridge`)

Windows port of [`usb-gamepad-rumble-bridge`](https://github.com/Raj-Kashyap001/usb-gamepad-rumble-bridge)
(Android): plug in a generic USB gamepad (`0810:0001`) and it automatically
appears in Windows as a **virtual Xbox 360 controller (XInput)** with
**working rumble** — no per-game configuration.

## Why this exists

The pad is a DirectInput/HID device. Modern Windows games overwhelmingly
expect XInput (Xbox) controllers, and the physical pad's HID driver exposes
no force feedback to Windows (`joy.cpl` shows no rumble test), even though
the hardware accepts rumble packets — the exact situation the Android
bridge solves with `uinput` + hidraw.

### How Android routes it vs. how Windows routes it

| | Android (existing repo) | Windows (this repo) |
|---|---|---|
| Physical input | `/dev/input/eventX` (evdev) | Raw HID reports via HidSharp |
| Physical rumble | 5-byte hidraw write `01 00 00 SS WW` | Same 5-byte HID output report |
| Virtual device | `/dev/uinput` EV_FF device, same VID/PID | ViGEmBus virtual Xbox 360 controller |
| Hide physical | `EVIOCGRAB` + unlink node | HidHide driver: only `RumbleBridge.exe` (whitelisted) can open the pad |
| Auto-start on plug | inotify on `/dev` | 500 ms poll loop inside a Windows Service (boot) + tray toast agent at logon |

On Windows the *actual* kernel driver involved is **ViGEmBus** (signed,
by Nefarius): it creates virtual gamepads that XInput treats as real Xbox
controllers. This app is the userspace bridge around it, mirroring the
Android daemon's structure:

```
Physical USB Gamepad (0810:0001)
  ├── HID input reports ──▶ RumbleBridge ──▶ ViGEmBus ──▶ "Xbox 360 Controller" (XInput P1)
  │                                  ▲                              │
  │                                  │                              games call XInputSetState
  └── HID output report ◀── FfEngine ┘ ◀── ViGEm FeedbackReceived (Large/SmallMotor)
        01 00 00 SS WW
```

## Install (one package)

Download `RumbleBridge-windows-x64.zip` (from `packaging\make-release.ps1`),
extract it **anywhere writable** (e.g. Downloads — not inside the ZIP,
not Program Files), then right-click **`Install.ps1` → Run with PowerShell**
and approve the UAC prompts. That's the whole install:

1. ViGEmBus driver (virtual Xbox 360 controllers)
2. HidHide driver (hides the physical pad from all apps except the bridge)
3. Bridge build (self-contained `RumbleBridge.exe` is bundled; the
   installer only builds from source if the bundled exe is missing/stale,
   installing a user-local .NET 8 SDK automatically in that case)
4. HidHide rules for your pad found on the *current* USB port
5. Windows Service `RumbleBridge` (auto-start at boot, no window ever;
   log at `publish\rumble-bridge.log`) + tray notification agent at logon
   (toast on pad connect/disconnect; log at `publish\notifications.log`)
6. Verification summary (driver / Xbox pad / hiding checks)

From a clone it is the same thing:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install.ps1
```

Uninstall (removes auto-start + unhides the pad; signed drivers are left
for other apps unless you remove them in Settings > Apps): right-click
`Uninstall.ps1` → Run with PowerShell.

Then just plug the pad in. Verify with `Win+R` → `joy.cpl`: you should see
**only** the **Xbox 360 Controller** — the generic USB Gamepad is hidden.

> **Same USB port every time:** HidHide keys on the device instance path,
> which changes if you move the pad to a different port. If the generic
> pad reappears after a port change, replug it and re-run
> `packaging\install.ps1` (or re-hide it with `HidHideCLI --dev-hide`).
> After first configuring HidHide, unplug/replug the pad once (or restart
> its device node) for cloaking to take effect on the existing device stack.

## Usage

```
RumbleBridge [options]

  --vid <hex>      Physical USB VID   (default: 0810)
  --pid <hex>      Physical USB PID   (default: 0001)
  --dump-raw       Print raw HID reports + decoded state (button-mapping calibration)
  --test-rumble    Rumble strong 1s, weak 1s, both, ramp; then stop and exit
  --list           Show the matching HID device and exit
  --service        Run as Windows Service (auto when started by SCM)
  -v, --verbose    Log every rumble packet written to the pad
  -h, --help
```

The Windows Service does this automatically from boot; plug/unplug the
pad freely — it bridges on plug (with a **"Gamepad connected"** toast
with gamepad icon), stops the motors and tears down the virtual pad on
unplug (**"Gamepad disconnected"** toast), and re-bridges on the next
plug, exactly like the Android daemon. This pad has no Home button, so
**Right Alt acts as the Xbox Guide button** (the tray agent watches the
keyboard in your session and forwards it to the service).

### Resource usage

Measured on the dev machine (service + agent running, pad connected, idle):

| Component | Private memory | Working set* | CPU idle (15 s sample) |
|---|---|---|---|
| `RumbleBridge` service | 11.7 MB | 37.4 MB | 0.00% of one core |
| Notifications agent | 12.9 MB | 63.3 MB | ~0.5% of one core (50 ms key poll) |
| ViGEmBus + HidHide drivers | kernel, a few MB pool | — | ~0 |

\* Working set counts shared .NET/WinForms runtime pages in both
processes; private memory is the true per-process footprint
(**~25 MB total**). While playing, forwarding adds <1% of one core
(per-report work is a few dozen field copies + one ViGEm submit).
The supervisor polls for the pad at 2 Hz only while it's absent, and
the session loop wakes at 10 Hz for the Guide-button tick.

### Testing rumble without a game

```powershell
.\publish\RumbleBridge.exe --test-rumble
```

Expect: strong motor → weak motor → both → softer ramp → stop. This writes
the same packets the Android bridge sends (`01 00 00 FF 00`, `01 00 00 00 FF`,
`01 00 00 00 00`).

### Calibrating the button mapping

Icon: Xbox controller illustration from Wikimedia Commons
(`File:Xbox Controller.svg`, CC0 — thank you, OpenClipart contributors).

Generic `0810:0001` clones come in a few bit-layout variants. If a button
does the wrong thing in games:

```powershell
.\publish\RumbleBridge.exe --dump-raw
```

Press each button/stick and watch which byte/bit changes, then fix the
constants in `HidGamepad.MapButtons()` (they are isolated there on purpose,
with `TODO-VERIFY` notes) and rebuild.

## Rumble protocol (unchanged from Android)

5-byte HID output report:

| Byte | Value | Meaning |
|---|---|---|
| 0 | `0x01` | Report ID |
| 1 | `0x00` | Constant |
| 2 | `0x00` | Constant |
| 3 | `0x00–0xFF` | Strong (large) motor |
| 4 | `0x00–0xFF` | Weak (small) motor |

Scaling/dedup/stop behaviour is ported 1:1 from `ff_engine.c`
(`mag>>8` clamp-to-1, duplicate suppression, `01 00 00 00 00` on
stop/disconnect/shutdown).

## Known limitations

- **Hiding needs HidHide + the same USB port.** The physical pad is hidden
  by the HidHide driver for all processes except the whitelisted
  `RumbleBridge.exe`. If you move the pad to another USB port, its device
  instance path changes and it will be visible again until re-hidden
  (re-run `packaging\install.ps1`). Verified: a non-whitelisted process
  enumerates **zero** `0810` HID devices while the bridge still works.
- **Triggers are digital.** Physical L2/R2 are buttons, so Xbox triggers are
  emitted as 0/255. Analogue triggers would need hardware with slider axes.
- One pad at a time (single-instance lock). Multi-pad support would mean
  one bridge session/virtual pad per physical device.

## Building from source

```powershell
dotnet publish src\RumbleBridge\RumbleBridge.csproj -c Release -r win-x64 --self-contained true -o publish
dotnet publish src\RumbleBridge.Notifications\RumbleBridge.Notifications.csproj -c Release -r win-x64 --self-contained true -o publish
```

Dependencies: `HidSharp` (physical HID), `Nefarius.ViGEm.Client`
(ViGEmBus user-mode client). Runtime requirements: ViGEmBus driver ≥ 1.17
and HidHide driver (both installed by `packaging\install.ps1`).

## Troubleshooting

- **`ViGEmBus is not available`** — install the driver (`packaging\install.ps1`),
  reboot if prompted, confirm a device named *Virtual Gamepad Emulation Bus*
  exists in Device Manager.
- **Pad not found** — run `--list`; try a rear USB port + a data cable
  (charge-only cables carry power but no HID), and check `joy.cpl` shows
  *USB Gamepad*.
- **No rumble in a game** — run `--test-rumble` first. If the pad rumbles
  there but not in-game, the game is using the physical DirectInput pad
  instead of XInput, or has rumble disabled in its options.
- **Game / joy.cpl sees two controllers** — HidHide cloaking didn't apply
  to this instance path: replug the pad (same port) once after installing,
  or re-run `packaging\install.ps1`. Check with
  `HidHideCLI --dev-list --cloak-state` (expect the `0810:0001` instance
  listed and `--cloak-on`).
- **Pad completely gone, no Xbox pad either** — the service isn't running
  (check `Get-Service RumbleBridge`, `publish\rumble-bridge.log`, and that
  the tray agent is running). The physical pad stays hidden from
  non-whitelisted apps by design; restart the service
  (`Restart-Service RumbleBridge`, admin).
