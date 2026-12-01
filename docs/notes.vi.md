# Ghi chú phát triển (tiếng Việt)

> Nhật ký kỹ thuật trong quá trình viết ZoneControl: quyết định, số đo trên máy, sự cố và cách khắc phục.
> Tài liệu chính: [README](../README.md) · giao thức phần cứng: [hardware.md](hardware.md).

Bộ phần mềm thay thế ZOTAC ONE Launcher (QuickSetting, DatabaseService, HandheldService, app Zotac.ONE)
cho máy **ZOTAC ZONE** (Ryzen 7 8840U / Radeon 780M, Windows 11).

Hiện có: thư viện lõi `ZoneCore`, CLI `zonectl` (GĐ0) và side panel `zonepanel` (GĐ1). Tất cả chạy song song
được với phần mềm ZOTAC (không đụng HID, không đụng EC/quạt).

## Cấu trúc

```
ZoneControl.sln
src/ZoneCore/            thư viện lõi (net8.0-windows)
  Power/Tdp              TdpController: đọc/ghi STAPM/fast/slow (giới hạn cứng 8–30 W), 2 backend:
                         pawnio (module ký RyzenSMU, mặc định) và ryzenadj (dự phòng)
  Power/RyzenAdjNative   P/Invoke libryzenadj (viết theo header ryzenadj.h)
  Power/Epp              EPP (PERFEPP/PERFEPP1) của power scheme đang dùng, qua powrprof
  Power/PowerMode        Windows power mode = overlay scheme (Efficiency/Balanced/Performance)
  Device/Battery         GetSystemPowerStatus + WMI root\WMI BatteryStatus/FullChargedCapacity
  Device/Brightness      WMI WmiMonitorBrightness(Methods)
  Device/Volume          Core Audio IAudioEndpointVolume (loa và mic mặc định)
  Hid/HidDevice          truy cập HID tối giản (SetupAPI + hid.dll), mở chia sẻ
  Hid/ZoneGamepad        giao thức cấu hình firmware tay cầm (GĐ2)
  Ec/PawnIo, Ec/ZoneEc   EC (quạt, nhiệt độ) qua PawnIO + module ký sẵn LpcIO (GĐ4)
  State/RestoreStore     lưu giá trị GỐC trước lần ghi đầu tiên (JSON)
  ZoneSettings           đường ghi duy nhất: lưu giá trị gốc → ghi; Restore() trả lại
src/zonectl/             CLI
src/ZoneService/         service Windows (SYSTEM) giữ TDP, IPC named pipe (GĐ3)
src/ZonePanel/           side panel WPF (GĐ1)
  Native/ZotacKeyHook    low-level keyboard hook cho nút ZOTAC (LCtrl+LWin+F18)
  Native/XInput          đọc tay cầm (xinput1_4) khi panel đang mở
  Services/Hardware      mọi lệnh phần cứng chạy tuần tự trên thread nền
  Services/Radios        Wi-Fi/Bluetooth qua Windows.Devices.Radios
tools/fetch-ryzenadj.ps1 tải libryzenadj chính thức vào native/ryzenadj (không commit)
tools/fetch-pawnio-modules.ps1  tải module PawnIO đã ký (LpcIO.bin) vào native/pawnio (không commit)
tools/install-service.ps1, uninstall-service.ps1
tools/make-icon.py       vẽ icon (chữ Z nghiêng kiểu gaming, có glow) → assets/icon.png, icon.ico (16–256 px), icon-preview.png
reference/               mã dịch ngược app ZOTAC — CHỈ để tra giao thức/hằng số, bị gitignore
```

## Cài đặt nhanh (bản đóng gói)

Trên máy dev: `powershell -ExecutionPolicy Bypass -File tools\publish.ps1` → `dist\ZoneControl.zip`.
Trên ZONE: giải nén, mở PowerShell **admin** trong thư mục đó, chạy `.\install.ps1`. Script kiểm tra .NET 8 / PawnIO /
ViGEm / HidHide (chỉ cảnh báo, không tự cài), dừng panel + service, chép `C:\Tools\zonectl`, `C:\Tools\zonepanel` (giữ
`zonepanel.json`, `profiles.json`, `state\`), cài/cập nhật service vào `C:\Program Files\ZoneControl\service`, đặt
panel tự chạy khi đăng nhập (`-NoAutostart` để bỏ) và bật panel nếu đang ở phiên màn hình. Dùng lại để cập nhật.

## Build

Cần .NET 8 SDK trở lên (máy chạy cần .NET 8 Desktop/Runtime x64, hoặc publish self-contained).

```powershell
powershell -ExecutionPolicy Bypass -File tools\fetch-ryzenadj.ps1
powershell -ExecutionPolicy Bypass -File tools\fetch-pawnio-modules.ps1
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

## TDP qua PawnIO (thay libryzenadj + inpoutx64)

`TdpController` mặc định dùng module ký **RyzenSMU.bin** của PawnIO: hộp thư MP1 (msg 0x3B10528, response 0x3B10578,
args 0x3B10998; 0x14/0x15/0x16 = STAPM/fast/slow, mW) được ghi/đọc qua `ioctl_write/read_smu_register` của module
(chỉ cho phép vùng 0x3B10xxx), bảng PM qua `ioctl_resolve/update/read_pm_table` (map trong driver PawnIO, không dùng
inpoutx64). Mỗi giao dịch giữ mutex `Global\Access_PCI` (chuẩn chung với LibreHardwareMonitor) và mutex
`Global\ZoneControl.RyzenAdj`. Chỉ bật cho Phoenix/Phoenix2/Hawk Point; CPU khác hoặc lỗi → tự lùi về libryzenadj.
Chọn tay: biến môi trường `ZONE_TDP_BACKEND=pawnio|ryzenadj|auto`.

Đã thử trên máy: đọc khớp libryzenadj (15/18/16 W, bảng 0x4C0009); đặt 12 W qua PawnIO → libryzenadj đọc 12/12/12;
13/20/15 riêng lẻ; khôi phục; ZoneService đặt/giữ/thôi giữ TDP qua PawnIO. Từ đây WinRing0 + inpoutx64 không còn được
nạp (trừ khi phải lùi về libryzenadj). `zonectl tdp get --direct` in tên backend.
Trên máy đã xoá đăng ký driver `inpoutx64` (đang để AUTO_START) và WinRing0 không còn; chỉ còn PawnIO.

## ZoneService (GĐ3)

Service `ZoneControlService` (LocalSystem) sở hữu RyzenAdj và mở `\\.\pipe\ZoneControl` cho người dùng thường:

- Panel và `zonectl tdp set <W>` tự đi qua service khi nó chạy → **panel không cần admin để đổi TDP**.
- Service nhớ TDP mong muốn trong `%ProgramData%\ZoneControl\service.json`, áp lại lúc khởi động, sau sleep (power event)
  và mỗi 10 s nếu giới hạn SMU bị đổi (enforce). `zonectl svc clear` hoặc "Khôi phục gốc" trong panel: thôi giữ TDP
  và trả về giá trị trước khi service đổi lần đầu.
- Mọi giá trị qua pipe đều bị ZoneCore kiểm tra (TDP 8–30 W). Log: `%ProgramData%\ZoneControl\service.log`.
- Lệnh: `zonectl svc status`, `zonectl svc clear`, `zonectl tdp set 15` (qua service), `--direct` để bỏ qua service.
- Chạy thử không cài: `zoneservice.exe --console` (PowerShell admin).
- Cài/gỡ: `tools\install-service.ps1 -Source <thư mục publish>` (copy vào `C:\Program Files\ZoneControl\service`; service
  SYSTEM không được chạy từ thư mục người dùng ghi được như `C:\Tools`), `tools\uninstall-service.ps1`.

**Bài học (BSOD 0x93, 2026-12-01):** libryzenadj map bảng SMU qua `inpoutx64.sys` (2008), driver này giữ MỘT handle section
chung. Service giữ bảng map lâu dài trong khi `zonectl` map/unmap song song → driver đóng nhầm handle → màn hình xanh
`INVALID_KERNEL_HANDLE` (minidump: `inpoutx64.sys`, tiến trình `zoneservice.exe`). Sửa: `TdpController` giữ mutex
toàn máy `Global\ZoneControl.RyzenAdj` suốt vòng đời và không bao giờ được giữ lâu (mở → dùng → đóng). Service ZOTAC
(`ZotacHandheldDatabaseService`) cũng nạp libryzenadj bản cũ và không biết mutex này; các lần chạy song song với nó chưa gây
lỗi, nhưng nên tắt nó khi GĐ3 thay thế đủ (quạt/chế độ tay cầm còn phụ thuộc nó).

## Quạt / EC (GĐ4)

EC của ZONE truy cập qua cổng Super I/O 0x4E/0x4F theo kiểu "EC RAM gián tiếp" của ITE: thanh ghi 0x2E/0x2F
(index/data), 0x11 = byte cao địa chỉ, 0x10 = byte thấp, 0x12 = dữ liệu. Dùng PawnIO (driver ký, đã cài trên máy) với
module `LpcIO.bin` (slot 1 = 0x4E/0x4F) — không cần WinRing0. Mỗi chuỗi truy cập giữ mutex
`Global\Access_ISABUS.HTP.Method` (chuẩn chung của LibreHardwareMonitor/HWiNFO).

| Địa chỉ EC | Ý nghĩa |
|---|---|
| 0x44A | 1 = điều khiển quạt bằng tay, 0 = EC tự động |
| 0x44B | duty quạt 0–255 |
| 0x462 | nhiệt độ CPU °C |
| 0x470 | một nhiệt độ khác (°C, đang tìm hiểu) |
| 0x476/0x477 | tốc độ quạt RPM (byte cao/thấp) — quạt tắt hẳn ở tải thấp (0 rpm) |

Điều khiển quạt (ZoneService, lưu trong `%ProgramData%\ZoneControl\fan.json`):

- **Auto**: EC tự điều khiển (không ghi gì). **Fixed**: duty cố định. **Curve**: duty theo nhiệt độ CPU, nội suy tuyến tính
  giữa các điểm `[°C, %]` trong `fan.json` (mặc định 45→0, 55→30, 65→45, 75→65, 85→85, 90→100), giảm tối đa 5 %/2 s.
- An toàn: trả quyền cho EC khi service dừng/tắt máy/sleep, khi lỗi 3 lần liên tiếp; ≥ 85 °C duty tối thiểu 80 %;
  chỉ cho ghi 2 ô 0x44A/0x44B; từ chối ghi nếu `ZotacHandheldDatabaseService` đang chạy (nó truy cập EC không khoá).
- Panel: thẻ "Quạt" trong tab Hiệu năng (Tự động / Đường cong / Cố định + thanh trượt); "Khôi phục gốc" trả quạt về Auto.
- `zonectl fan`, `zonectl fan set 60`, `zonectl fan curve`, `zonectl fan auto` (qua service; `--direct` ghi một lần để thử),
  `zonectl ec dump 440 64` (hex dump chỉ đọc).
- Đã thử trên máy: 40 % ≈ 2200 rpm, 60 % ≈ 3100 rpm, 70 % ≈ 3500 rpm, 0 % quạt dừng; dừng service → EC tự động lại.

## Phím tắt tay cầm, OSD, overlay

Giữ **View (Back)** rồi bấm: **LB/RB** TDP −/+1 W · **D-pad ↑/↓** độ sáng ±10 · **←/→** âm lượng ±10 · **Y** bật/tắt gyro aim ·
**X** bật/tắt overlay. Mỗi lần hiện OSD 1,5 s ở giữa phía trên (xuyên chuột, không lấy focus). Panel đọc tay cầm 25 Hz
ở nền, tạm nghỉ khi panel đang mở. Lưu ý: game vẫn thấy các nút này (trừ khi đang chạy gyro aim).
Overlay (ô "Overlay" ở tab Cơ bản hoặc View+X): một dòng góc trái trên — TDP (công suất thật), nhiệt CPU, quạt, pin %/W,
giờ; chưa có FPS (cần PresentMon/ETW). Cấu hình `zonepanel.json` → `hotkeys`: `enabled`, `modifier` (back/start/guide/
ls/rs), `tdpStep`, `brightnessStep`, `volumeStep`, `overlayOnStart`. Thử không màn hình: `zonepanel --hotkey-test tdp+ vol-`.

**Hai núm xoay (dial) dưới cần analog:** báo qua HID `mi_01&col01` (usage 1/5), input report 3 — byte dữ liệu 2:
bit 0/1 = dial phải lên/xuống, bit 3/4 = dial trái lên/xuống, mỗi nấc một report, **không có sự kiện nhấn**. Windows bỏ
qua report này (trước đây service ZOTAC xử lý), nên panel đọc ở luồng nền, gộp nấc mỗi 60 ms rồi làm theo chức năng chọn
ở tab Nút: Sáng / Âm / TDP / RGB / Cuộn chuột / Media (bài sau-trước) / Tắt; mặc định trái = độ sáng, phải = âm lượng
(`dials` trong `zonepanel.json`: `left`, `right`, `volumeStep`, `brightnessStep`, `invert`). `zonectl hid dials 10`
in report thô trong 10 s để kiểm tra.

Giới hạn sạc pin: **không làm** — app ZOTAC không có tính năng này và không có địa chỉ EC nào được ghi lại; ghi mò vào EC
có thể làm hỏng việc sạc.

## Hồ sơ theo game

Thẻ "Hồ sơ game" ở tab Cơ bản. Panel xem cửa sổ đang ở trên cùng mỗi 2 s (bỏ qua Explorer, Steam, trình duyệt, chính
panel…). Chỉnh TDP/chế độ nguồn/EPP/quạt/gyro/map nút trong game rồi bấm **Lưu cho game này** → `profiles.json` cạnh
panel (theo tên exe, ví dụ `eldenring.exe`; map nút lưu nguyên khối firmware, chỉ những nút khác mặc định).

- Game có hồ sơ lên trên cùng → panel ghi lại giá trị hiện tại của đúng những mục hồ sơ đặt (gồm cả "service chưa giữ
  TDP"), rồi áp hồ sơ. Alt-Tab ra ngoài vẫn giữ; game thoát → trả lại các giá trị đó.
- Khi lưu hồ sơ lúc game đang chạy, "trạng thái trước" là trạng thái lúc panel thấy game lần đầu.
- Thử không cần màn hình: `zonepanel --profile-test` (Notepad đóng vai game: TDP 12 W, quạt 40 %, M1 → F; đóng Notepad →
  về lại đúng như trước — đã thử trên máy).

## Gyro aim (giữ L2 → gyro điều khiển cần phải)

Cần **ViGEmBus** (tay cầm Xbox 360 ảo) và **HidHide** (giấu tay cầm thật khỏi game) của Nefarius — đã cài trên máy
(ViGEmBus 1.22.0, HidHide 1.5.230, bản ký chính thức từ GitHub). Sau khi cài HidHide phải khởi động lại thiết bị tay cầm
(`pnputil /restart-device`) hoặc máy để bộ lọc gắn vào.

- Panel (phiên người dùng) đọc tay cầm thật qua XInput (~500 Hz), tạo tay cầm ảo, chép mọi nút/cần/cò sang; khi giữ L2
  (cấu hình được) thì cộng tốc độ xoay gyro (cảm biến BMI160 qua Windows.Devices.Sensors, luồng riêng) vào cần phải.
  Rung từ game được chuyển về tay cầm thật.
- ZoneService (SYSTEM) cấu hình HidHide: thêm panel vào danh sách được thấy, giấu `HID\...IG_00` và `USB\...MI_00`
  (bàn phím/chuột ảo MI_01 — nút ZOTAC — không bị giấu), rồi chỉ bật/tắt cloak. **Tự hiện lại tay cầm** khi panel thoát
  hoặc chết (kiểm tra mỗi 2 s; thử: giết panel → tay cầm hiện lại sau ~2 s), khi service khởi động và khi service dừng.
- Bật: tab Tay cầm → "Gyro aim" (lưu vào `zonepanel.json`, tự bật lại khi panel khởi động).
- Cấu hình `zonepanel.json` → `gyro`: `activation` (LT/RT/LB/RB/always), `triggerThreshold`, `fullScaleDps` (độ/giây cho
  lệch cần tối đa — nhỏ hơn = nhạy hơn), `verticalRatio`, `antiDeadzone`, `noiseDps`, `yawAxis` (y hoặc z), `invertX`, `invertY`.
- Kiểm tra không cần màn hình: `zonepanel --gyro-test 10 [--always]`; `zonectl xinput` cho biết một tiến trình thường
  (như game) thấy những slot nào.
- Bài học: `HidHideCLI` chỉ cho một client mỗi lúc và `--dev-unhide` trên thiết bị USB từng treo → service chỉ cấu hình
  danh sách một lần, sau đó chỉ bật/tắt cloak, mọi lời gọi CLI giới hạn 10 s; client pipe chờ tối đa 15 s.

## Cài đặt firmware tay cầm (GĐ2)

Kênh cấu hình: interface `mi_03` của VID 0x1EE9 (hoặc 0x1E19) PID 0x1590, collection usage 1/0, output/input report 65 byte
(report ID 0). Gói 64 byte: `[0]=0xE1`, `[2]`=số thứ tự, `[3]=60`, `[4]`=lệnh, `[5..61]`=tham số, `[62..63]`=CRC-16
big-endian trên byte 4..61 (CRC-16/CCITT đảo bit, poly 0x8408, init 0). Phản hồi về input report cùng lệnh ở `[4]`.

```
zonectl hid list | hid info
zonectl hid deadzone set 10 85 10 85     # cần trái/phải: vùng chết tâm, vùng chết rìa (%)
zonectl hid trigger set 2 100 2 100      # cò trái/phải: đầu, cuối (%)
zonectl hid vibration set 100 100        # rung trái/phải 0-100
zonectl hid led set --effect rainbow --speed normal --brightness 75
zonectl hid colors 0 set FF8800          # bộ màu 0 hoặc 1: 1 màu cho cả 10 LED, hoặc 10 màu
zonectl hid curve 0                      # đường cong cần trái (4 điểm x,y)
zonectl hid map                          # map của mọi nút (profile đang dùng)
zonectl hid map M1 key:f                 # nút sau M1 → phím F
zonectl hid map M2 ctrl+shift+key:s      # tổ hợp phím (tối đa 6 phím + Ctrl/Shift/Alt/Win)
zonectl hid map RB lmb                   # → chuột trái; đích khác: a b x y lb rb lt rt up down left right ls rs,
                                         #   lmb rmb mmb mb4 mb5 wheelup wheeldown, none (tắt nút)
zonectl hid save                         # ghi vào flash của tay cầm
zonectl restore hid-deadzone             # (hoặc restore all)
```

- Thay đổi chỉ nằm trong RAM của tay cầm tới khi tắt máy, trừ khi chạy `hid save`. Mỗi lệnh ghi lưu giá trị gốc như GĐ0.
- Đọc/ghi được ngay cả khi `ZotacHandheldDatabaseService` đang chạy (mở HID chế độ chia sẻ, mỗi handle nhận bản sao phản hồi).
  Nhưng service đó có CSDL profile riêng và sẽ ghi đè khi đổi profile/khởi động lại/thức dậy — dứt điểm ở GĐ3.
- Rung: firmware chỉ dùng 2 byte đầu của lệnh (trái/phải); app gốc cũng vậy.
- Map nút (lệnh 0xA1 ghi / 0xA2 đọc): nguồn = M1 M2, 4 hướng của 2 touchpad, LB RB LT RT A B X Y, D-pad, LS RS. Khối đích 32 byte:
  [0..3] bitmap nút tay cầm, [4] Ctrl/Shift/Alt/Win (bit), [6..11] mã phím HID usage, [12] nút chuột (bit), [15] cuộn
  (1 lên, 0xFF xuống), phần còn lại là di chuyển chuột. Được lưu/khôi phục nguyên khối (`restore hid-map-m1`...).
  Mặc định đọc được trên máy: M1/M2 trống, cạnh trái/phải touchpad phải = chuột trái/phải, các nút khác = chính nó.
- Đã thử trên máy (fw 1.3.9.1, hw 1.5.0): đọc toàn bộ; ghi + đọc lại + khôi phục vùng chết cần/cò, rung, LED, màu.
  Map nút: ghi + đọc lại + khôi phục M1/M2/RB. Chưa thử: hiệu ứng đèn nhìn bằng mắt, `hid save`, đổi profile,
  bấm thử nút đã map trên màn hình.

## zonepanel (GĐ1)

```powershell
dotnet publish src\ZonePanel -c Release -o artifacts\zonepanel
```
Copy `artifacts\zonepanel` vào `C:\Tools\zonepanel\` và mở `zonepanel.exe`.

- Bám mép phải màn hình chính, cao bằng vùng làm việc (trừ taskbar), luôn nằm trên, không hiện ở taskbar/Alt-Tab
  (WS_EX_TOOLWINDOW), ẩn khi bấm ra ngoài, Esc/B hoặc bấm lại nút ZOTAC.
- **Scale riêng, bỏ qua DPI Windows:** 1 đơn vị bố cục = `uiScale` pixel vật lý (mặc định 1.76). Rộng thật = `width` × `uiScale`
  (mặc định 460 × 1.6 = 736 px). Windows để 150% hay 100% đều không ảnh hưởng.
- Bốn tab **Cơ bản** (Wi-Fi, Bluetooth, loa, mic, độ sáng, âm lượng), **Hiệu năng** (chế độ nguồn, TDP, EPP, quạt,
  khôi phục), **Tay cầm** (rung, vùng chết tâm của 2 cần, bật/tắt gyro aim, đèn RGB, khôi phục, lưu vào tay cầm) và
  **Nút** (map nút: chọn nút nguồn → chọn một hay nhiều đích → Áp dụng / Mặc định / Lưu; chỉnh gyro: độ nhạy −/+,
  nút kích hoạt L2/R2/L1/R1/Luôn, đảo X/Y — áp dụng ngay khi đang chạy). LB/RB hoặc PageUp/PageDown để chuyển tab.
  Tab Nút dài hơn màn hình nên cuộn được bằng cảm ứng (các tab khác không cuộn để vuốt không đụng thanh trượt). Ở 1.6× (tới khoảng 1.9×) mỗi tab vừa một màn hình 1080p, không phải cuộn.
- Nội dung: đồng hồ, pin, Wi-Fi, Bluetooth, tắt loa, tắt mic, độ sáng, âm lượng, chế độ nguồn Windows,
  TDP (slider + preset), EPP, "Khôi phục gốc" (TDP/EPP/chế độ nguồn về giá trị trước lần đổi đầu tiên), "Thoát panel".
- Điều khiển: cảm ứng/chuột; bàn phím mũi tên/Enter/Space/Esc; tay cầm D-pad hoặc cần trái = di chuyển
  (trái/phải trên slider = chỉnh), A = chọn, B = đóng, LB/RB = đổi tab. Tay cầm chỉ được đọc khi panel đang mở.
- Nút ZOTAC: hook WH_KEYBOARD_LL bắt LCtrl+LWin+F18. Với `captureZotacKey: true`, F18 bị nuốt nên QuickSetting gốc
  không mở cùng lúc, và một phím giả (VK 0xFF) được gửi để nhả Win không mở Start menu.
- Dòng lệnh: `zonepanel` (mở/hiện), `--hidden` (chạy ẩn), `--toggle`, `--exit`, `--snapshot file.png [--perf] [--height N]` (render ra ảnh, để debug).
- Cấu hình `zonepanel.json` cạnh exe (tạo tự động lần đầu): `width`, `uiScale`, `side`, `tdpMin`, `tdpMax`, `tdpPresets`,
  `captureZotacKey`, `hideOnDeactivate`, `gamepad`, `reapplyTdpOnResume`, `use24hClock`,
  `language` (`auto` = theo ngôn ngữ Windows, `vi`, `en`; thử nhanh bằng `zonepanel --lang en`). Sửa xong thì thoát panel rồi mở lại.

**Quyền admin cho RyzenAdj:** panel chạy quyền thường (asInvoker). Mọi thứ trừ TDP chạy được không cần admin; mục TDP bị khoá
và có nút "Mở lại với quyền admin" (hiện hộp UAC, bản thường tự thoát và nhường cho bản admin). Để khỏi bấm UAC mỗi lần:
tạo scheduled task "At logon" + "Run with highest privileges" chạy `zonepanel.exe --hidden` (chưa tạo — cần người dùng đồng ý).
Lâu dài (GĐ3) TDP sẽ do service riêng (SYSTEM) làm qua named pipe, panel không cần admin.
Lưu ý: hook của tiến trình quyền thường có thể không nhận phím khi cửa sổ đang focus là app chạy admin (UIPI);
chạy panel bằng admin thì không bị.

### Tắt QuickSetting gốc (đã làm trên máy 2026-12-01)

`ZotacHandheldService` chỉ làm watchdog: cứ 5 s chạy lại `ZotacHandheldQuickSetting.exe` vào phiên người dùng
(và nạp RyzenAdj/WinRing0). Đã chuyển nó sang Manual và dừng; `ZotacHandheldDatabaseService` vẫn chạy (HID, quạt, RGB).
Không sửa/xoá file nào trong `C:\Program Files\Zotac\QuickSetting\` (QsScaleHook giữ nguyên).

```powershell
sc.exe config ZotacHandheldService start= demand
Stop-Service ZotacHandheldService; Stop-Process -Name ZotacHandheldQuickSetting
```
Hoàn tác:
```powershell
sc.exe config ZotacHandheldService start= auto; Start-Service ZotacHandheldService
```

### Gỡ hẳn phần mềm ZOTAC (đã làm trên máy 2026-12-02)

Đã gỡ toàn bộ: app Store `Zotac.ONE` 2.1.44, MSI "ZOTAC ONE Launcher Service" 2.1.44
(`{9B2260A5-B8BC-4AAF-8D36-D171F7E916C2}`, gỡ luôn `ZotacHandheldService`/`ZotacHandheldDatabaseService` và cả thư mục
`C:\Program Files\ZOTAC`, gồm QuickSetting + QsScaleHook), giá trị Run `ZotacHandheldHotkeyTray` (HKLM WOW6432Node).
Không có driver ZOTAC nào trong driver store. Sau khi gỡ: ZoneControlService, panel, HID tay cầm, TDP (PawnIO), quạt
vẫn chạy bình thường.

Bản sao lưu: `C:\Tools\_backup\ZOTAC-2026-12-02\` (thư mục Program Files ZOTAC 366 MB, `.reg` của khoá Run và hai
service, log gỡ MSI). Hoàn tác: cài lại ZOTAC ONE từ trang hỗ trợ ZOTAC; nếu chỉ cần QsScaleHook/QuickSetting thì chép
lại thư mục `QuickSetting` từ bản sao lưu.

### Giới hạn sạc pin: đã dò, không có cách phần mềm (2026-12-02)

- QuickSetting của ZOTAC không có tính năng này (`BatteryManager` chỉ đọc WMI).
- ACPI (DSDT + 30 SSDT, lấy từ `HKLM\HARDWARE\ACPI`): không có `_BMC`/`_BMD`; WMI duy nhất là AMD AOD.
- Vùng EC của BIOS `ECF2` = SystemMemory 0xFE800400, dài 0xFF, tức EC RAM 0x400–0x4FF (trùng địa chỉ dùng qua
  0x4E/0x4F). Trường đáng chú ý: 0x484 B1DC (4200 mAh), 0x486 B1FV (mV), 0x488 B1FC, 0x48C B1ST (2 = đang sạc),
  0x48D B1CR (mA), 0x48F B1RC, 0x491 B1VT (mV), 0x493 BPCN (%), 0x46A TBAT (°C), 0x467 CHGR, 0x4EE CHSH,
  0x4EF BALT, 0x407 SHIP (ship mode, **không bao giờ ghi**).
- CHSH/BALT/CHGR được đặt tên nhưng không method ACPI nào dùng. Đã thử ghi 80 vào CHSH rồi BALT, mỗi lần 30 s, khi
  đang sạc ở 98%: giá trị giữ nguyên nhưng không ảnh hưởng tới trạng thái/dòng sạc; đã trả về 0.
- Kết luận: cần ZOTAC thêm vào BIOS/EC. Ngoài ra chỉ còn cách dùng ổ cắm thông minh ngắt theo % pin.

## Thành phần bên thứ ba

| Thành phần | Nguồn | License |
|---|---|---|
| ViGEmBus 1.22.0, HidHide 1.5.230 | https://github.com/nefarius (cài riêng trên máy, không phân phối kèm) | BSD-3 / MIT |
| Nefarius.ViGEm.Client 1.21.256 | NuGet | MIT |
| PawnIO module RyzenSMU.bin 0.2.12 | cùng gói PawnIO.Modules | LGPL-2.1 |
| PawnIO module LpcIO.bin 0.2.12 | https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12 (sha256 `09698897…af9d`) | LGPL-2.1 |
| PawnIO driver/PawnIOLib.dll | https://pawnio.eu (cài sẵn trên máy, không phân phối kèm) | GPL-2.0 (driver) |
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
- **GĐ1 (xong, chờ kiểm tra trên màn hình):** side panel `zonepanel` (WPF), bật bằng nút ZOTAC, dùng ZoneCore trực tiếp;
  vẫn chạy cạnh service ZOTAC. QuickSetting gốc chưa bị tắt.
- **GĐ2 (lõi, CLI, tab Tay cầm xong; chưa có map nút/profile/đường cong trong panel):** cài đặt firmware qua HID (gamepad/dial VID 0x1EE9 PID 0x1590; thiết bị phụ VID 0x2E2C PID 0x8008):
  RGB Spectra, deadzone, độ nhạy, rung, profile. Khi thử phải dừng `ZotacHandheldDatabaseService` để tránh tranh HID.
- **GĐ3 (đang làm):** service riêng (SYSTEM, IPC named pipe). Xong: giữ TDP (áp lại lúc khởi động/sau sleep/khi bị đổi),
  panel đổi TDP không cần admin. Đã cài trên máy 2026-12-01 (`ZoneControlService`, Automatic, LocalSystem,
  tự khởi động lại khi lỗi). Còn: áp lại cài đặt tay cầm, profile theo game, rồi tắt
  `ZotacHandheldDatabaseService` (cần thay phần quạt/chế độ tay cầm trước — GĐ4).
- **GĐ4 (đang làm):** quạt qua EC + PawnIO xong (Auto/Fixed/Curve, có chốt an toàn); `ZotacHandheldDatabaseService` đã
  dừng (Manual) từ 2026-12-01. Còn: kiểm tra những gì service ZOTAC từng lo (chế độ tay cầm, touchpad/chuột, núm xoay)
  và làm thay; map nút (firmware + CLI + tab Nút); gyro aim (xong, cần chỉnh trên màn hình); hồ sơ theo game (xong); đổi profile tay cầm; đường cong cần analog; (đã thay libryzenadj/inpoutx64 bằng
  PawnIO RyzenSMU); calibration/cập nhật firmware (rủi ro cao, để cuối).
