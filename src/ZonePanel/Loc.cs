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
        ["Khôi phục gốc (TDP · EPP · chế độ nguồn)"] = "Restore original (TDP · EPP · power mode)",
        ["SMU: giới hạn {0} · đang dùng {1} W · {2} °C"] = "SMU: limit {0} · using {1} W · {2} °C",
        ["Đã đặt TDP {0} W"] = "TDP set to {0} W",
        [" · quạt {0} rpm"] = " · fan {0} rpm",
        ["Áp lại TDP {0} W sau khi thức dậy"] = "Re-applied TDP {0} W after resume",
        ["Không có gì để khôi phục."] = "Nothing to restore.",
        ["Đã huỷ yêu cầu quyền admin."] = "Admin request cancelled.",
        // controller
        ["Rung"] = "Vibration", ["Vùng chết cần"] = "Stick dead zone", ["Đèn RGB"] = "RGB lighting",
        ["Khôi phục gốc"] = "Restore original", ["Lưu vào tay cầm"] = "Save to controller",
        ["Chưa lưu thì mất khi tắt máy; service ZOTAC có thể ghi đè."] = "Unsaved changes are lost at power-off; the ZOTAC service may overwrite them.",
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
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            Apply(child);
    }
}
