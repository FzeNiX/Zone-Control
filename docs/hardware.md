# ZOTAC GAMING ZONE — hardware notes

What ZoneControl knows about the ZONE's hardware interfaces, verified on one unit (Ryzen 7 8840U "Hawk Point",
controller firmware 1.3.9.1 / hardware 1.5.0, Windows 11). Offsets are decimal unless written as `0x…`. Everything not marked otherwise was read and written on the device.

## Controller (USB VID `0x1EE9` or `0x1E19`, PID `0x1590`)

| Interface | Usage page/usage | What it is |
|---|---|---|
| `MI_00` (XUSB) | — | Xbox 360 controller seen by XInput |
| `IG_00` | 1 / 5 | the same pad as HID (DirectInput) |
| `MI_01&COL01` | 1 / 5 | **dials** (input report 3, 4 bytes) |
| `MI_01&COL02` | 1 / 6 | keyboard — the ZOTAC button sends **LCtrl + LWin + F18** here |
| `MI_01&COL03..05` | 1 / 2, 1 / 5 | mouse / touchpads |
| `MI_02&COL01..03` | 1 / 0 | other vendor collections (9-byte input) |
| `MI_03` | 1 / 0 | **configuration channel** (65-byte output and input reports) |

### Configuration channel (`MI_03`)

Write an output report (report ID 0) and read input reports until one carries the same command byte.

```text
byte  0     0xE1 tag
byte  2     sequence number (free running)
byte  3     60 (payload size)
byte  4     command
byte  5..61 arguments
byte 62..63 CRC-16 of bytes 4..61, big endian
            (CRC-16/CCITT reflected: poly 0x8408, init 0, no final xor)
```

| Cmd (set / get) | Meaning | Arguments / reply |
|---|---|---|
| `0xFA` get | device info | reply [5] status, [6..13] id, [14..17] VID/PID, [18] LED zones, [19..21]+[25..26] fw, [22..24] hw |
| `0xB1` / `0xB2`, `0xB3` | set / get active profile, profile count | [5] profile id |
| `0xFB` | save settings to flash | — |
| `0xF1` | restore profile defaults *(not exercised)* | — |
| `0xA5` / `0xA6` | stick dead zone | L inner, L outer, R inner, R outer (outer stored as 100 − value) |
| `0xB4` / `0xB5` | trigger dead zone | [5,6] lock positions, then L start, L end, R start, R end (end stored as 100 − value) |
| `0xA9` / `0xAA` | vibration | left, right (0–100); two more bytes exist but are ignored |
| `0xBA` / `0xBB` | stick response curve | stick (0 L, 1 R), then 4 × (x, y) |
| `0xA3` / `0xA4` | touchpad cursor speed (read only so far) | 1–10 |
| `0xB8` / `0xB9` | turbo buttons *(not exercised)* | bitmap A B X Y LB RB LT RT |
| `0xAD` / `0xAE` sub 0 | RGB colours | [6] LED set (0/1), 10 × RGB from byte 9 |
| `0xAD` / `0xAE` sub 1 | RGB speed | 0 slow, 1 normal, 2 fast |
| `0xAD` / `0xAE` sub 2 | RGB effect | 0 rainbow, 1 breathe, 2 stars, 3 fade, 4 dance, 5 flash, 6 wink, 7 random, 240 off |
| `0xAD` / `0xAE` sub 3 | RGB brightness | 0, 25, 50, 75, 100 |
| `0xA1` / `0xA2` | **button mapping** | [5] source button, [6..37] target block (below) |
| `0xBD` | motor test *(not exercised)* | L trigger, R trigger, L rumble, R rumble |

Set commands reply with the same command and a status byte (0 = OK) at [5], or at [6] for the `0xAD` family.

### Button mapping

Source IDs: 1 M1, 2 M2, 3–6 left touchpad up/down/left/right, 7–10 right touchpad up/down/left/right,
11 LB, 12 RB, 13 LT, 14 RT, 15 A, 16 B, 17 X, 18 Y, 19–22 D-pad up/down/left/right, 23 LS, 24 RS.

Target block (32 bytes from packet byte 6):

```text
[0] bit0 up, bit1 down, bit2 left, bit3 right, bit6 LS, bit7 RS
[1] bit0 LB, bit1 RB, bit4 A, bit5 B, bit6 X, bit7 Y
[2] bit0 LT, bit1 RT
[4] modifiers: bit0 LCtrl, 1 LShift, 2 LAlt, 3 LWin, 4 RCtrl, 5 RShift, 6 RAlt, 7 RWin
[6..11]  up to 6 keyboard keys as USB HID usage IDs (page 0x07)
[12] mouse buttons: bit0 left, 1 right, 2 middle, 3 back, 4 forward
[15] wheel: 1 up, 0xFF down
[16..]   mouse movement fields (absolute/relative), not decoded here
```

Factory mapping: every pad button maps to itself, the right touchpad's left/right edges click the left/right mouse
button, M1/M2 and the other touchpad directions do nothing.

### Dials

Input report 3 on `MI_01&COL01`, one report per detent, no press event. Data byte 2 (report byte 3):
bit 0 right dial up, bit 1 right dial down, bit 3 left dial up, bit 4 left dial down. Windows does not act on it.

### Gyro / accelerometer

A Bosch BMI160 exposed to Windows as a sensor (`ACPI\BMI0160`): `Windows.Devices.Sensors.Gyrometer` and
`Accelerometer`, minimum report interval 10 ms. Over SSH (non-interactive session) readings barely arrive;
the panel reads them in the user's session.

## Embedded controller (fan)

ITE EC reached through the Super I/O config ports **0x4E/0x4F** with the "indirect EC RAM" registers:

```text
write 0x2E→0x4E, 0x11→0x4F, 0x2F→0x4E, addr_hi→0x4F      (address high)
write 0x2E→0x4E, 0x10→0x4F, 0x2F→0x4E, addr_lo→0x4F      (address low)
write 0x2E→0x4E, 0x12→0x4F, 0x2F→0x4E, then read/write 0x4F   (data)
```

ZoneControl does this through PawnIO's `LpcIO` module (slot 1 = 0x4E/0x4F, `ioctl_superio_outb/inb`) while holding
`Global\Access_ISABUS.HTP.Method`.

| EC RAM | Meaning |
|---|---|
| `0x44A` | 1 = manual fan control, 0 = EC curve |
| `0x44B` | fan duty 0–255 (≈ 2200 rpm at 40 %, 3100 at 60 %, 3500 at 70 %) |
| `0x462` | CPU temperature °C |
| `0x470` | another temperature (°C) |
| `0x476` / `0x477` | fan speed rpm, high / low byte (0 when the EC stops the fan at low load) |

The stock service reads `0x44B` every second through WinRing0 without a lock, so do not write the EC while it runs.
The firmware's WMI path (`root\WMI UMAInterface.SetEcValue`) does not exist on this BIOS.

## APU power limits (SMU)

Hawk Point is reported as "Phoenix" by PawnIO's RyzenSMU module (code name 23); both use the same mailboxes.

```text
MP1 mailbox   message 0x3B10528   response 0x3B10578   arguments 0x3B10998 + 4·i
  0x14 STAPM limit, 0x15 fast (PPT) limit, 0x16 slow limit — argument in mW
  response: 1 ok, 0xFF failed, 0xFE unknown command, 0xFD rejected (prerequisite), 0xFC busy
PM table      version 0x4C0009, via RyzenSMU ioctl_resolve/update/read_pm_table
  0x00 STAPM limit  0x04 STAPM value  0x08 fast limit  0x0C fast value
  0x10 slow limit   0x14 slow value   0x40 tctl limit  0x44 tctl value   (float, W / °C)
```

Default limits after boot on the test unit: 15 / 18 / 16 W (STAPM / fast / slow). The stock software allows 8–30 W.
Hold `Global\Access_PCI` around SMU access (shared convention with other hardware tools).

## Windows side

- Power mode overlays: efficiency `961cc777-2547-4f9d-8174-7d86181b8a7a`, balanced `00000000-…`,
  performance `ded574b5-45a0-4f42-8737-46345c09c238` (`PowerGet/SetActiveOverlayScheme`).
- EPP: `PERFEPP` `36687f9e-e3a5-4dbf-b1dc-15eb381c6863` and `PERFEPP1` (…6864) in the processor subgroup.
- Panel brightness: WMI `WmiMonitorBrightness(Methods)`.
