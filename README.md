<p align="center">
  <img src="assets/icon-256.png" width="112" alt="ZoneControl icon">
</p>

<h1 align="center">ZoneControl</h1>

<p align="center">
  An open replacement for the ZOTAC ONE launcher on the <b>ZOTAC GAMING ZONE</b> handheld:<br>
  a quick-settings side panel, a CLI and a small system service — no ZOTAC software required.
</p>

<p align="center">
  <img src="docs/images/panel-overview.png" alt="ZonePanel: Basic, Performance, Controller and Buttons tabs">
</p>

> **Unofficial.** Not affiliated with or endorsed by ZOTAC. It talks to the APU's power management (SMU), the
> embedded controller (fan) and the controller firmware directly. It was written and tested on one ZONE
> (Ryzen 7 8840U, controller firmware 1.3.9.1, Windows 11). Use at your own risk.

## Features

**Quick-settings panel** (`zonepanel`) — slides in from the right edge when you press the **ZOTAC button**
(it listens for the button's Ctrl+Win+F18 combo), fully usable with the gamepad (D-pad/stick, A, B, LB/RB for tabs)
or touch, sized in physical pixels with its own scale so Windows' 150 % scaling does not blow it up.
English and Vietnamese UI.

| Tab | What's in it |
|---|---|
| **Basic** | Wi-Fi, Bluetooth, speaker mute, mic mute, stats overlay toggle, brightness, volume, per-game profile |
| **Performance** | Windows power mode, **TDP** 8–28 W (slider + presets), CPU EPP, **fan** (EC auto / temperature curve / fixed %) |
| **Controller** | vibration strength, stick dead zone, gyro aim on/off, RGB lighting (effect, brightness, speed, colour), save to controller |
| **Buttons** | remap the **back buttons M1/M2** to a controller button, key, mouse button/wheel or a combo of two; **dial** functions; **gyro aim** options; opens the full-screen mapper |

- **Full-screen mapper** — a drawing of the ZONE where every remappable control (24 buttons including both touchpads'
  directions, plus the two dials) can be picked with the gamepad or by touch, then mapped to controller buttons,
  mouse buttons/wheel, keys and key combos; *Default*, *Save to controller*, *Restore all*.

  <img src="docs/images/mapper.png" width="720" alt="Full-screen button mapper">

- **Gyro aim** — hold **L2** (configurable) and the gyro moves the right stick. The physical pad is mirrored to a
  virtual Xbox 360 pad (ViGEmBus) and hidden from games (HidHide); it is un-hidden automatically if the panel exits.
- **Per-game profiles** — tune TDP / power mode / EPP / fan / gyro / button mapping in a game, press *Save for this game*;
  it is applied whenever that game is in front and the previous state comes back when it exits.
- **Dials** under the sticks — brightness, volume, TDP, RGB brightness, mouse wheel or media keys.
- **Controller shortcuts** — hold **View** + LB/RB (TDP −/+), D-pad (brightness / volume), Y (gyro), X (overlay), with an OSD.
- **Stats overlay** — TDP and real package power, CPU temperature, fan rpm, battery % and W, clock.
- **Safe changes** — every write remembers the original value first; *Restore original* puts it back.

**Shows above the Xbox full-screen experience.** The service starts the panel with the UIAccess token flag and the
panel creates its windows topmost from the start, so they sit in Windows' UIAccess z-band (like the on-screen keyboard)
instead of the normal desktop band — no code-signing certificate needed.

**Service** (`ZoneControlService`, runs as SYSTEM) keeps the chosen TDP applied (after sleep and if something else
changes it), runs the fan curve, and hides the physical pad for gyro aim — so the panel itself never needs admin rights.

**CLI** (`zonectl`) exposes all of it for scripting and testing:

```text
zonectl status                       # TDP, fan, EPP, power mode, battery, brightness, volume
zonectl tdp set 15                   # through the service when it runs (kept applied)
zonectl fan curve | fan set 60 | fan auto
zonectl hid info                     # controller firmware, dead zones, vibration, RGB, stick curves
zonectl hid map M1 key:f             # remap a button   (hid map M2 ctrl+shift+key:s, hid map RB lmb, …)
zonectl hid save                     # store controller settings in its flash
zonectl restore all                  # undo every change zonectl made
```

## Requirements

- ZOTAC GAMING ZONE with Windows 11 (other Phoenix/Hawk Point handhelds may work for TDP only).
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0).
- [PawnIO](https://pawnio.eu) driver — used for TDP (SMU) and the fan (EC) through its signed modules.
- For gyro aim only: [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) and
  [HidHide](https://github.com/nefarius/HidHide/releases). After installing HidHide, restart the controller
  (sign out/in or reboot) so its filter attaches.

## Install

1. Download or build `ZoneControl.zip` (see [Build](#build)) and unpack it on the ZONE.
2. Open **PowerShell as administrator** in that folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   It checks the prerequisites (warns only), installs `zonectl` and `zonepanel` to `C:\Tools\…` and the service to
   `C:\Program Files\ZoneControl\service`. The service starts the panel in your session at sign-in/unlock and
   restarts it if it is missing (Explorer's startup apps are postponed under the Xbox full-screen experience, so
   they are not used). *Exit panel* keeps it closed until the next sign-in/unlock. Run `install.ps1` again to update;
   your settings, game profiles and restore data are kept.

### Replacing the ZOTAC software

ZoneControl and ZOTAC's services fight over the same hardware (the fan EC, the controller, the SMU), so once you are
happy with ZoneControl stop them:

```powershell
sc.exe config ZotacHandheldService start= demand; Stop-Service ZotacHandheldService           # QuickSetting watchdog
sc.exe config ZotacHandheldDatabaseService start= demand; Stop-Service ZotacHandheldDatabaseService
Stop-Process -Name ZotacHandheldQuickSetting -ErrorAction SilentlyContinue
```

Undo with `start= auto` + `Start-Service`. Nothing of ZOTAC's is deleted.

ZoneControl does not need any of ZOTAC's software, so you can also remove it completely: uninstall *ZOTAC ONE*
(the Store app) and *ZOTAC ONE Launcher Service* from Settings → Apps, and delete the `ZotacHandheldHotkeyTray`
value under `HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run`. ZOTAC's installer from their
support site puts it all back.

### Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall-service.ps1     # gives TDP back, removes the service + its data
Remove-Item C:\Tools\zonepanel, C:\Tools\zonectl -Recurse
```

## Configuration

`C:\Tools\zonepanel\zonepanel.json` (created on first run; quit the panel from its *Exit panel* button and start it
again after editing):

| Key | Meaning |
|---|---|
| `width`, `uiScale` | panel width in layout units and its own scale (physical width = width × uiScale; default 460 × 1.76) |
| `language` | `auto`, `en`, `vi` |
| `tdpMin`, `tdpMax`, `tdpPresets` | TDP range and preset buttons (hard limit 8–30 W) |
| `captureZotacKey` | swallow the ZOTAC button's key so other apps do not also react |
| `gyro` | `enabled`, `activation` (LT/RT/LB/RB/always), `fullScaleDps`, `verticalRatio`, `antiDeadzone`, `yawAxis`, `invertX`, `invertY` |
| `hotkeys` | `enabled`, `modifier` (back/start/guide/ls/rs), `tdpStep`, `brightnessStep`, `volumeStep`, `overlayOnStart` |
| `dials` | `left`, `right` (brightness/volume/tdp/rgb/scroll/media/none), `volumeStep`, `brightnessStep`, `invert` |

Per-game profiles live in `C:\Tools\zonepanel\profiles.json`; the fan curve in `C:\ProgramData\ZoneControl\fan.json`
(`[°C, %]` points); the service log in `C:\ProgramData\ZoneControl\service.log`, the panel log in
`%LOCALAPPDATA%\ZoneControl\panel.log`; panel autostart in `C:\ProgramData\ZoneControl\launcher.json`.

## How it works

```text
 zonepanel (user session)          zonectl (CLI)
   UI, gamepad/touch, hotkeys,        scripting, diagnostics
   gyro → ViGEm pad, profiles,            │
   dials, overlay                         │
        │  \\.\pipe\ZoneControl            │
        └──────────────┬──────────────────┘
               ZoneControlService (SYSTEM)
               TDP keeper · fan curve · HidHide
                        │
                    ZoneCore (library)
   ┌───────────────┬────────────────┬─────────────────┬──────────────┐
   SMU (TDP)       EC (fan)         controller HID     Windows APIs
   PawnIO          PawnIO           config channel,    powrprof, WMI,
   RyzenSMU.bin    LpcIO.bin        dials              Core Audio, radios
```

The hardware details (controller HID protocol, button-mapping blocks, dial reports, EC map, SMU mailbox) are written
up in [docs/hardware.md](docs/hardware.md). Development notes (Vietnamese) are in [docs/notes.vi.md](docs/notes.vi.md).

### Safety notes

- TDP is limited to 8–30 W in the library itself; the panel defaults to 8–28 W.
- Only the two fan registers of the EC can be written; manual fan control is refused while ZOTAC's service runs
  (it accesses the EC without a lock), is handed back to the EC when the service stops, the machine sleeps or reads
  fail, and is forced to ≥ 80 % above 85 °C.
- TDP goes through PawnIO's signed RyzenSMU module. The older path (libryzenadj with WinRing0 + inpoutx64) is only a
  fallback: inpoutx64 caused a bugcheck (0x93) when two processes mapped the SMU table at once, so the library now
  serialises all SMU access machine-wide and never keeps it open.
- Controller changes stay in the controller's RAM until you press *Save to controller* / `zonectl hid save`.

## Build

Requires the .NET 8 SDK (or newer) on Windows and Python 3 with Pillow only to regenerate the icon.

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1    # → dist\ZoneControl\ and dist\ZoneControl.zip
```

`publish.ps1` fetches the native pieces it needs into `native\` (not committed): the RyzenAdj Windows library
(fallback backend) and the signed PawnIO modules, both pinned by version and SHA-256.

```text
src/ZoneCore      library: power (TDP, EPP, power mode), EC, controller HID, devices, IPC, restore store
src/ZoneService   Windows service
src/ZonePanel     WPF side panel
src/zonectl       CLI
tools/            publish / install / fetch scripts, icon generator
```

## Third-party components

| Component | Use | License |
|---|---|---|
| [PawnIO](https://pawnio.eu) driver + [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) (RyzenSMU, LpcIO) | SMU and EC access | GPL-2.0 (driver, installed separately) / LGPL-2.1 (modules) |
| [RyzenAdj](https://github.com/FlyGoat/RyzenAdj) (`libryzenadj`) | fallback TDP backend | LGPL-3.0 (dynamically loaded) |
| [ViGEmBus](https://github.com/nefarius/ViGEmBus), [HidHide](https://github.com/nefarius/HidHide) | gyro aim (installed separately) | BSD-3-Clause / MIT |
| [Nefarius.ViGEm.Client](https://github.com/nefarius/ViGEm.NET) | virtual pad client | MIT |
| [ZOTAC ZONE illustration](https://github.com/victor-borges/handheld-controller-glyphs) (victor-borges/handheld-controller-glyphs) | drawing in the button mapper (`assets/zone-controller.svg`) | MIT (`assets/zone-controller.LICENSE.txt`) |
| System.Management, System.ServiceProcess.ServiceController, System.Threading.AccessControl | .NET packages | MIT |

Protocol constants were learned by studying how the stock software talks to the hardware; no ZOTAC code is included.

## License

[MIT](LICENSE). Third-party components keep their own licenses (see above); binaries built with `publish.ps1`
include RyzenAdj's and the PawnIO modules' license texts next to the files they cover.
