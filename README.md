# zone-control

Bộ phần mềm thay thế ZOTAC ONE Launcher (QuickSetting, DatabaseService, HandheldService, app Zotac.ONE)
cho máy **ZOTAC ZONE** (Ryzen 7 8840U / Radeon 780M, Windows 11).

Hiện ở **Giai đoạn 0**: thư viện lõi `ZoneCore` + CLI `zonectl`, chạy song song được với phần mềm ZOTAC
(không đụng HID, không đụng EC/quạt).

## Cấu trúc

```
ZoneControl.sln
src/ZoneCore/            thư viện lõi (net8.0-windows)
  Power/RyzenAdjNative   P/Invoke libryzenadj (viết theo header ryzenadj.h)
  Power/Tdp              TdpController: đọc/ghi STAPM/fast/slow (giới hạn cứng 8–30 W)
  Power/Epp              EPP (PERFEPP/PERFEPP1) của power scheme đang dùng, qua powrprof
  Power/PowerMode        Windows power mode = overlay scheme (Efficiency/Balanced/Performance)
  Device/Battery         GetSystemPowerStatus + WMI root\WMI BatteryStatus/FullChargedCapacity
  Device/Brightness      WMI WmiMonitorBrightness(Methods)
  Device/Volume          Core Audio IAudioEndpointVolume (thiết bị phát mặc định)
  State/RestoreStore     lưu giá trị GỐC trước lần ghi đầu tiên (JSON)
  ZoneSettings           đường ghi duy nhất: lưu giá trị gốc → ghi; Restore() trả lại
src/zonectl/             CLI
tools/fetch-ryzenadj.ps1 tải libryzenadj chính thức vào native/ryzenadj (không commit)
reference/               mã dịch ngược app ZOTAC — CHỈ để tra giao thức/hằng số, bị gitignore
```

## Build

Cần .NET 8 SDK trở lên (máy chạy cần .NET 8 Desktop/Runtime x64, hoặc publish self-contained).

```powershell
powershell -ExecutionPolicy Bypass -File tools\fetch-ryzenadj.ps1
dotnet publish src\zonectl -c Release -o artifacts\zonectl
# self-contained (không cần runtime trên máy):
dotnet publish src\zonectl -c Release -o artifacts\zonectl-sc --self-contained true
```

Copy cả thư mục `artifacts\zonectl` sang máy (ví dụ `C:\Tools\zonectl\`). `libryzenadj.dll`, `WinRing0x64.dll/.sys`,
`inpoutx64.dll` phải nằm cạnh `zonectl.exe`.

## Dùng

```
zonectl status
zonectl tdp get
zonectl tdp set 15                       # stapm=fast=slow=15 W (8–28 W; 28–30 W cần --force)
zonectl tdp set --stapm 15 --fast 20 --slow 17
zonectl epp get | epp set 50 [--ac 40] [--dc 60]
zonectl powermode get | powermode set efficiency|balanced|performance
zonectl brightness [get] | brightness set 60
zonectl volume [get] | volume set 40 | volume mute | volume unmute
zonectl saved                            # xem giá trị gốc đã lưu
zonectl restore [all|tdp|epp|powermode|brightness|volume]
```

TDP cần quyền Administrator (RyzenAdj dùng driver WinRing0). Các lệnh khác chạy bằng quyền thường.

**Khôi phục:** lần đầu một giá trị bị đổi, giá trị gốc được ghi vào `state\restore.json` cạnh exe
(hoặc `%LOCALAPPDATA%\ZoneControl\` nếu thư mục exe không ghi được). Đổi tiếp nhiều lần vẫn giữ giá trị gốc ban đầu.
`zonectl restore` ghi lại giá trị gốc và xoá bản ghi tương ứng.

Lưu ý:
- TDP do SMU giữ tới khi bị ghi đè; service ZOTAC (`ZotacHandheldDatabaseService`) sẽ ghi đè khi người dùng đổi
  profile trong QuickSetting. Khởi động lại máy cũng trả về mặc định BIOS.
- EPP đọc/ghi là giá trị trong power scheme; power mode overlay của Windows có thể còn điều chỉnh EPP thực tế.
- Power mode overlay chỉ áp dụng khi plan là Balanced.

## Thành phần bên thứ ba

| Thành phần | Nguồn | License |
|---|---|---|
| libryzenadj.dll v0.19.0 | https://github.com/FlyGoat/RyzenAdj/releases/tag/v0.19.0 (`libryzenadj-win64.zip`, sha256 `d5c3c35f…dae6`) | LGPL-3.0 (liên kết động) |
| WinRing0x64.dll/.sys | đi kèm zip RyzenAdj (OpenLibSys) | BSD-style; driver có CVE-2020-14979 — sẽ thay bằng PawnIO ở GĐ4 |
| inpoutx64.dll | đi kèm zip RyzenAdj | freeware |
| System.Management | NuGet, Microsoft | MIT |

Driver `WinRing0x64.sys` trong bản v0.19.0 trùng hash với bản ZOTAC cài sẵn (`WinRing0_1_2_0`) nên hai bên dùng chung được.

## Đã kiểm thử (ZOTAC ZONE, 2026-12-01)

`status` đọc đúng: HawkPoint, TDP 28/28/28 W, EPP AC=33 DC=50, power mode Performance, pin, độ sáng 67%, âm lượng 100%.
`tdp set 15` → SMU báo 15/15/15 W, giữ sau 8 s (service ZOTAC không ghi đè); `tdp set --fast 20` → 15/20/15;
`restore` → 28/28/28. EPP, power mode, độ sáng, âm lượng/mute: ghi → đọc lại đúng → khôi phục đúng.
Giá trị ngoài phạm vi (5 W, 29 W không --force, 35 W, EPP 200) bị từ chối và không tạo bản ghi khôi phục.

## Lộ trình

- **GĐ0 (xong):** ZoneCore + zonectl — TDP, EPP, power mode, pin, độ sáng, âm lượng, có khôi phục.
- **GĐ1:** side panel overlay mới (WPF/WinUI, không theo kích thước cố định 675 DIP của app gốc), bật bằng nút ZOTAC
  (tổ hợp F18 + LCtrl + LWin). Dùng ZoneCore trực tiếp; vẫn chạy cạnh service ZOTAC.
- **GĐ2:** cài đặt firmware qua HID (gamepad/dial VID 0x1EE9 PID 0x1590; thiết bị phụ VID 0x2E2C PID 0x8008):
  RGB Spectra, deadzone, độ nhạy, rung, profile. Khi thử phải dừng `ZotacHandheldDatabaseService` để tránh tranh HID.
- **GĐ3:** service riêng (chạy SYSTEM, IPC named pipe với overlay) thay `ZotacHandheldDatabaseService` +
  `ZotacHandheldService`; áp profile theo game, tự áp lại TDP sau sleep/resume.
- **GĐ4 (khó):** quạt qua EC (port 0x4E/0x4F, ctrl 0x44A, duty 0x44B, tốc độ 0x476/0x477) bằng PawnIO thay WinRing0;
  map chuột/bàn phím; calibration/cập nhật firmware.
