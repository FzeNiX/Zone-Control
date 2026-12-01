using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ZonePanel;

/// <summary>
/// UI language. Vietnamese is the source language; the key of every entry is the Vietnamese text itself,
/// so untranslated strings simply stay Vietnamese. Set <see cref="Lang"/> before building windows.
/// </summary>
public static class Loc
{
    public static string Lang { get; private set; } = "vi";
    public static CultureInfo Culture => new(Lang == "vi" ? "vi-VN" : "en-US");

    /// <summary>"vi", "en" or "auto" (Windows display language: Vietnamese → vi, anything else → en).</summary>
    public static void Init(string? setting)
    {
        var s = (setting ?? "auto").Trim().ToLowerInvariant();
        Lang = s is "vi" or "en" ? s : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi" ? "vi" : "en";
    }

    private static readonly Dictionary<string, string> En = new()
    {
        // tabs / basic
        ["Cơ bản"] = "Basic", ["Hiệu năng"] = "Performance", ["Tay cầm"] = "Controller",
        ["Tắt loa"] = "Speaker off", ["Tắt mic"] = "Mic off", ["Thoát panel"] = "Exit panel",
        // performance
        ["Tiết kiệm"] = "Efficiency", ["Cân bằng"] = "Balanced",
        ["Cần quyền admin để đổi TDP — mở lại với quyền admin"] = "TDP needs admin rights — restart as admin",
        ["Cần quyền admin để đọc/đặt TDP"] = "TDP needs admin rights",
        ["  0 hiệu năng · 100 tiết kiệm"] = "  0 performance · 100 efficiency",
        ["Khôi phục gốc (TDP · EPP · nguồn · quạt)"] = "Restore original (TDP · EPP · power · fan)",
        ["SMU: giới hạn {0} · đang dùng {1} W · {2} °C"] = "SMU: limit {0} · using {1} W · {2} °C",
        ["Đã đặt TDP {0} W"] = "TDP set to {0} W",
        ["Nút"] = "Buttons", ["Nút sau cần đổi"] = "Back button to remap", ["Thành (một nút, hoặc tổ hợp tối đa 2)"] = "Becomes (one target or a combo of up to 2)",
        ["M1 (sau trái)"] = "M1 (back left)", ["M2 (sau phải)"] = "M2 (back right)",
        ["Chưa lưu vào tay cầm thì thay đổi mất khi tắt máy."] = "Changes not saved to the controller are lost at power-off.",
        ["Lưu"] = "Save", ["Lưu vào tay cầm (giữ sau khi tắt máy)"] = "Save to the controller (kept after power-off)",
        ["Độ nhạy (1–20)"] = "Sensitivity (1–20)",
        ["Áp dụng"] = "Apply", ["Mặc định"] = "Default", ["Độ nhạy"] = "Sensitivity", ["Luôn"] = "Always",
        ["Đảo X"] = "Inv X", ["Đảo Y"] = "Inv Y", ["(không làm gì)"] = "(nothing)",
        [" · có phần chưa giải mã, Áp dụng sẽ thay thế"] = " · has undecoded parts, Apply replaces them",
        ["Đã đổi nút (chưa lưu vào tay cầm)."] = "Button remapped (not saved to the controller yet).",
        ["gyro luôn bật"] = "gyro always on",
        ["Hồ sơ game"] = "Game profile", ["Lưu cho game này"] = "Save for this game", ["Xoá hồ sơ"] = "Delete profile",
        ["chưa thấy game"] = "no game seen", ["Đang dùng hồ sơ: "] = "Profile active: ",
        ["Có hồ sơ (game chưa chạy): "] = "Has a profile (game not running): ",
        ["Chưa có hồ sơ. Chỉnh xong trong game rồi bấm Lưu."] = "No profile yet. Tune settings in the game, then press Save.",
        ["Chưa thấy game nào: mở game rồi bấm nút ZOTAC."] = "No game seen yet: start a game, then press the ZOTAC button.",
        ["Đã lưu hồ sơ {0}: {1}"] = "Profile saved for {0}: {1}", ["Đã xoá hồ sơ {0}"] = "Profile deleted for {0}",
        ["Đã áp hồ sơ {0}"] = "Profile applied: {0}", ["{0} đã thoát: trả lại cài đặt trước đó"] = "{0} exited: previous settings restored",
        ["Hồ sơ game lỗi: "] = "Game profile error: ",
        ["TDP: cần ZoneService hoặc quyền admin"] = "TDP: needs ZoneService or admin rights",
        ["Độ sáng {0}%"] = "Brightness {0}%", ["Âm lượng {0}%"] = "Volume {0}%",
        ["Gyro aim: bật"] = "Gyro aim: on", ["Gyro aim: tắt"] = "Gyro aim: off", ["quạt"] = "fan",
        ["Núm xoay (xoay lên = tăng)"] = "Dials (turn up = increase)", ["Trái"] = "Left", ["Phải"] = "Right",
        ["Sáng"] = "Light", ["Âm"] = "Vol", ["Cuộn"] = "Scroll", ["Đèn RGB {0}%"] = "RGB lighting {0}%",
        ["Map đầy đủ (toàn màn hình)…"] = "Full remapping (full screen)…",
        ["Chọn nút cần đổi trên máy"] = "Pick a control on the device", ["Mặt sau"] = "Back",
        ["Đang đọc map từ tay cầm…"] = "Reading the mapping from the controller…",
        ["Nút {0}"] = "Button {0}", ["Hiện tại: {0}"] = "Now: {0}",
        ["Tay cầm"] = "Controller", ["Chuột"] = "Mouse", ["Phím bổ trợ"] = "Modifiers", ["Phím"] = "Keys", ["Phím ảo"] = "Virtual keys (F13–F24)", ["Nền đen tuyệt đối cho màn OLED"] = "True-black background for the OLED screen",
        ["Chuột trái"] = "Left click", ["Chuột phải"] = "Right click", ["Chuột giữa"] = "Middle click",
        ["Chuột 4"] = "Mouse 4", ["Chuột 5"] = "Mouse 5", ["Cuộn lên"] = "Wheel up", ["Cuộn xuống"] = "Wheel down",
        ["Khôi phục tất cả"] = "Restore all", ["Đóng"] = "Close",
        ["Núm xoay trái"] = "Left dial", ["Núm xoay phải"] = "Right dial",
        ["Xoay lên = tăng, xoay xuống = giảm. Chọn chức năng:"] = "Turn up = increase, down = decrease. Function:",
        ["Độ sáng"] = "Brightness", ["Âm lượng"] = "Volume", ["Cuộn chuột"] = "Mouse wheel", ["Đèn RGB"] = "RGB lighting",
        ["Đã đổi chức năng núm xoay."] = "Dial function changed.", ["Đã khôi phục {0} nút."] = "Restored {0} button(s).",
        ["Mọi nút đang như mặc định."] = "All controls are at their defaults.", ["Đã đổi: "] = "Changed: ",
        ["Bật"] = "On", ["giữ L2 để ngắm bằng gyro"] = "hold L2 to aim with gyro", ["giữ {0} để ngắm bằng gyro"] = "hold {0} to aim with gyro",
        ["Quạt"] = "Fan", ["Tự động"] = "Auto", ["Đường cong"] = "Curve", ["Cố định"] = "Fixed",
        ["{0} rpm · {1}% · {2} °C"] = "{0} rpm · {1}% · {2} °C",
        ["Áp lại TDP {0} W sau khi thức dậy"] = "Re-applied TDP {0} W after resume",
        ["Không có gì để khôi phục."] = "Nothing to restore.",
        ["Đã huỷ yêu cầu quyền admin."] = "Admin request cancelled.",
        // controller
        ["Rung"] = "Vibration", ["Vùng chết cần"] = "Stick dead zone", ["Đèn RGB"] = "RGB lighting",
        ["Khôi phục gốc"] = "Restore original", ["Lưu vào tay cầm"] = "Save to controller",
        ["Chưa lưu vào tay cầm thì thay đổi mất khi tắt máy."] = "Changes not saved to the controller are lost at power-off.",
        ["Tắt"] = "Off", ["Cầu vồng"] = "Rainbow", ["Thở"] = "Breathe", ["Sao"] = "Stars", ["Chuyển màu"] = "Fade",
        ["Nhảy"] = "Dance", ["Nháy"] = "Flash", ["Chớp"] = "Wink", ["Ngẫu nhiên"] = "Random",
        ["Chậm"] = "Slow", ["Vừa"] = "Normal", ["Nhanh"] = "Fast",
        ["Màu đèn {0}"] = "LED colour {0}",
        ["Không đọc được tay cầm: "] = "Cannot read the controller: ",
        ["Đã lưu cài đặt vào tay cầm."] = "Settings saved to the controller.",
        ["Tay cầm: không có gì để khôi phục."] = "Controller: nothing to restore.",
        // misc
        ["Không cài được hook phím ZOTAC: "] = "Cannot install the ZOTAC key hook: ",
        ["Windows từ chối đổi Wi-Fi."] = "Windows refused to change Wi-Fi.",
        ["Windows từ chối đổi Bluetooth."] = "Windows refused to change Bluetooth.",
        ["ZonePanel đang chạy với quyền admin. Hãy dùng nút ZOTAC hoặc chạy lệnh này với quyền admin."] =
            "ZonePanel is running as admin. Use the ZOTAC button or run this command as admin.",
        ["Dịch vụ ZoneService"] = "ZoneService",
    };

    /// <summary>Translates a Vietnamese source string (optionally a composite format string).</summary>
    public static string L(string vi, params object?[] args)
    {
        var s = Lang == "en" && En.TryGetValue(vi, out var en) ? en : vi;
        return args.Length == 0 ? s : string.Format(CultureInfo.InvariantCulture, s, args);
    }

    /// <summary>Translates literal texts set in XAML (TextBlock/Run text, string Content) under <paramref name="root"/>.</summary>
    public static void Apply(DependencyObject root)
    {
        if (Lang == "vi") return;
        switch (root)
        {
            case TextBlock tb when tb.Inlines.Count > 1:
                foreach (var inline in tb.Inlines.ToList())
                    if (inline is Run r) r.Text = L(r.Text);
                break;
            case TextBlock tb:
                tb.Text = L(tb.Text);
                break;
            case ContentControl cc when cc.Content is string str:
                cc.Content = L(str);
                break;
        }
        if (root is FrameworkElement { ToolTip: string tip } fe) fe.ToolTip = L(tip);
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            Apply(child);
    }
}
